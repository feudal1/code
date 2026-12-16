# 默认桌面改不动？老海尔电视（Android 5.1/YunOS）开机自动进入自建 TVPlay 实录

> 设备：海尔 HRA920L，Android 5.1（YunOS 底），无 root。  
> 目标：开机直接进入我写的 TVPlay 并播放 CCTV-9；电脑可以不开机；之后再用 ESP32/ESP8266 做实体按键遥控。

---

## 一、先说结果

- 电视开机后约 **22 秒**，自动把 **TVPlay** 拉到前台，开始播放 CCTV-9。
- TVPlay 自带 HTTP 控制口 `7755` 和同端口的 UDP 自动发现；电脑可以关机。
- 局域网里用手机/ESP32/ESP8266 发一条 HTTP 请求，就能切央视频道、打开其他 App、再拉回 TVPlay。
- 默认桌面仍然是优酷，按 HOME 键也仍然回优酷（系统锁死，原因见下文）；**但“开机直接进我的 App”已经实现**。
- 电视完全关机时，Wi-Fi、ADB、7755 全都不通，开机还需要原遥控器或红外发射。**红外接收模块只是接收头，不能发射**。

---

## 二、为什么默认桌面改不动

这台电视的“应用设置”非常简单，只有「允许安装未知来源应用」和「系统应用显示通知」两个开关，没有「默认桌面」「默认应用」「清除数据」这类入口。电视的默认桌面是系统特权应用 `com.youku.taitan.tv`（优酷桌面）。

我先后试过：

1. 给 TVPlay 的 `MAIN` intent-filter 加 `HOME`、`DEFAULT` 类别；
2. 加 `android:priority="200"`；
3. 用 ADB 以 shell 身份调用 `PackageManager` 的 preferred activity 接口，把 TVPlay 写成 `MAIN + HOME` 的 always preferred activity。

第 3 步看起来是成功的：

```text
PackageManager.getHomeActivities() -> com.devin.tvplayer/.MainActivity
dumpsys package 里 Preferred Activities User 0:
  com.devin.tvplayer/.MainActivity
  mMatch=0x100000 mAlways=true
  Selected from:
    com.devin.tvplayer/.MainActivity
    com.youku.taitan.tv/com.youku.tv.home.activity.HomeActivity
```

但实际行为是：

- 按 HOME 键，仍然进 `com.youku.taitan.tv/com.youku.tv.home.activity.HomeActivity`；
- `am start -a android.intent.action.MAIN -c android.intent.category.HOME` 仍然解析到优酷；
- 重启电视，还是先进入优酷。

也就是说，**PackageManager 里“认了”TVPlay 是 preferred home，实际桌面选择却没走这个结果**。这台 5.1 的 YunOS 系统在桌面选择上有额外的锁定逻辑，具体实现没有源码就不深挖了。总之其他 Android 电视上常用的“改默认桌面”套路，在这台机器上不可靠。

另外，Android 5.1 没有 `cmd`、没有 `pm set-home-activity`；这台电视的 shell 也没有权限禁用/冻结系统桌面，机器没有 root，所以这条路线基本走不通。

> 补充：网上有海尔 YunOS 电视的主页键发的是自定义 `yunostv_homeshell://start_home`，需要注册 scheme 再加无障碍守护。我这里这台不同，HOME 键发的是标准 `MAIN + HOME`，但被强制解析到优酷。同品牌不同型号差异很大，不要直接照搬。

---

## 三、真正的转折：监听开机广播

既然桌面改不动，就换思路：**不换桌面，开机时自己把 App 拉起来**。

这台电视的 `logcat` 读不到东西，所以我把事件写到 `/sdcard/tvplay_crash.log`。之前注册了 `BOOT_COMPLETED`，但某次重启后查日志一条都没有，一度以为这台机器不给第三方发开机广播。后来把日志保留足够久再重启，看到了真实顺序：

```text
bootReceiver net action=android.net.wifi.WIFI_STATE_CHANGED up=22s
bootReceiver startActivity ok
bootReceiver alarms set +20s/+60s
surfaceCreated player=false
start src=[<CCTV-9 直播源>]
...
bootReceiver event action=android.intent.action.BOOT_COMPLETED
```

- 开机约 22 秒，**Wi-Fi 状态广播先到**；
- 约 90 多秒后，`BOOT_COMPLETED` 才到；
- 之前以为“收不到”，只是没等够。

所以让 `BootReceiver` 同时监听几种开机后会出现的网络广播：

```xml
<receiver
    android:name=".BootReceiver"
    android:exported="true">
    <intent-filter>
        <action android:name="android.intent.action.BOOT_COMPLETED" />
        <action android:name="android.net.wifi.WIFI_STATE_CHANGED" />
        <action android:name="android.net.wifi.STATE_CHANGE" />
        <action android:name="android.net.conn.CONNECTIVITY_CHANGE" />
    </intent-filter>
</receiver>
```

核心逻辑（简化示意）：

```java
public class BootReceiver extends BroadcastReceiver {
    private static volatile boolean netBootLaunched = false;

    @Override
    public void onReceive(Context context, Intent intent) {
        String action = intent.getAction();

        boolean boot = Intent.ACTION_BOOT_COMPLETED.equals(action);
        boolean net = "android.net.wifi.WIFI_STATE_CHANGED".equals(action)
                || "android.net.wifi.STATE_CHANGE".equals(action)
                || "android.net.conn.CONNECTIVITY_CHANGE".equals(action);

        boolean netBoot = false;
        if (net) {
            long up = SystemClock.elapsedRealtime();
            log("net action=" + action + " up=" + (up / 1000) + "s");
            if (up < 5 * 60 * 1000L && !netBootLaunched) {
                netBootLaunched = true;
                netBoot = true;
            }
        }
        if (!boot && !netBoot) return;

        try {
            context.startActivity(launchIntent(context));
            log("startActivity ok");
        } catch (Exception e) {
            log("startActivity fail: " + e);
        }

        // 桌面可能会抢焦点，20s / 60s 各补拉一次
        scheduleActivity(context, 20_000L, 0);
        scheduleActivity(context, 60_000L, 1);
    }

    private static Intent launchIntent(Context context) {
        Intent it = new Intent(context, MainActivity.class);
        it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        return it;
    }
}
```

有几个关键点：

1. **5 分钟窗口**：只在开机后 5 分钟内响应网络广播，否则日常 Wi-Fi 重连也会把 TVPlay 弹出来。
2. **只拉一次**：`netBootLaunched` 防止一次开机里收到多个网络广播时重复拉起。
3. **闹钟补拉**：`AlarmManager.setExact` + `PendingIntent.getActivity` 在 20/60 秒后再拉一次，防止被桌面盖住。
4. **保留 BOOT_COMPLETED**：网络广播先到，BOOT_COMPLETED 晚到，两者都触发也没关系；此时 TVPlay 已经在播，重复 startActivity 不会重新开播。
5. **启动后自动播 CCTV-9**：TVPlay 的 `handleIntent()` / `onResume()` 发现当前没在播放，会置 `autoplayLive`，等频道列表就绪后自动播放 CCTV-9。

实测结果：重启后 TVPlay 在前台，`/status` 返回正在播放，视频 surface 正常，问题解决。

---

## 四、TVPlay 的局域网控制接口

TVPlay 本身是一个纯 Java 的小播放器（没有 Google 依赖），在 Android 5.1 上用 `MediaPlayer + SurfaceView` 播放。为了遥控，我给它加了 HTTP 控制口（端口 `7755`）。常用接口：

| 接口 | 作用 |
|---|---|
| `GET /live?n=9` | 直接切 CCTV-9；n 支持 1～17，也认 `cctv-9` 或频道名 |
| `GET /launch?pkg=tvplay` | 把 TVPlay 拉回前台，没在播会续播 CCTV-9 |
| `GET /launch?pkg=com.github.tvbox.osc` | 打开已装的 TVBox |
| `GET /launch?pkg=youku` | 打开优酷 |
| `GET /launch?pkg=home` | 回电视主页 |
| `GET /status` | 返回播放状态、当前 URL 等 JSON |
| `GET /play?url=<编码后的地址>` | 播放任意流 |
| `GET /pause` `/resume` `/toggle` `/stop` | 暂停/继续/停止 |
| `GET /vol?pct=50` | 调音量 |
| `GET /tab?n=0..13` | 切列表页 |

举个实际请求：

```text
http://<电视IP>:7755/live?n=9
http://<电视IP>:7755/launch?pkg=tvplay
```

### 一个 5.1 上的小坑：自己拉不回自己

在 TVPlay 后台时，从自己的 HTTP 线程里调用 `startActivity` 或 `getLaunchIntentForPackage()` 去“拉起自己”，在 Android 5.1 上**任务不会回到前台**。后来改成：

```java
ActivityManager am = (ActivityManager) getSystemService(ACTIVITY_SERVICE);
am.moveTaskToFront(getTaskId(), 0);
```

并在 manifest 里加 `android.permission.REORDER_TASKS`。再配合 `/launch?pkg=tvplay`，就能从 TVBox 等 App 直接回到 TVPlay 并继续播 CCTV-9。

### UDP 自动发现：电视 IP 变了也不用改固件

电视 IP 由路由器 DHCP 分配，会变。与其每次改 ESP 固件，不如让电视自己应答发现：

- ESP 向 `255.255.255.255:7755`（或子网广播地址）发 UDP 文本 `TVPLAY_DISCOVER`；
- TVPlay 的 UDP 监听收到后回 `TVPLAY_IP <电视IP>`；
- ESP 用 `udp.remoteIP()` 拿到电视 IP，缓存起来。

ESP32/ESP8266 端找电视的代码示意：

```cpp
bool discoverTV() {
    WiFiUDP udp;
    if (!udp.begin(7755)) return false;

    for (int i = 0; i < 3; i++) {
        udp.beginPacket(IPAddress(255, 255, 255, 255), 7755);
        udp.write((const uint8_t*)"TVPLAY_DISCOVER", 15);
        udp.endPacket();

        uint32_t t0 = millis();
        while (millis() - t0 < 700) {
            if (udp.parsePacket()) {
                char buf[64];
                int len = udp.read(buf, sizeof(buf) - 1);
                buf[len] = 0;
                if (strncmp(buf, "TVPLAY_IP", 9) == 0) {
                    tvIp = udp.remoteIP();
                    udp.stop();
                    return true;
                }
            }
            delay(5);
        }
    }
    udp.stop();
    return false;
}
```

这里请求和响应用了不同前缀，是为了避免 ESP 收到自己广播的 `TVPLAY_DISCOVER` 时误判。

---

## 五、ESP32 / ESP8266 实体遥控

电视端接口准备好后，物理遥控就简单了：

- 按键一端接 GPIO，另一端接 GND；代码 `pinMode(pin, INPUT_PULLUP)`，按下为低；
- 只能用 3.3V 逻辑，不要把 5V 接到 GPIO；
- NodeMCU 可用 D1/D2/D5/D6/D7，避开 D3/D4/D8 启动脚；
- ESP32 引脚更多，后面如果要加红外收发模块也够用；
- ESP 只支持 2.4GHz Wi-Fi；电视 IP 通过前面的 UDP 广播自动找；
- 按一下键 → `GET http://<电视IP>:7755/live?n=9` 或 `/launch?pkg=...`。

一个 5 键映射示例：

| 按键 | 功能 | HTTP |
|---|---|---|
| 1 | 回 TVPlay | `/launch?pkg=tvplay` |
| 2 | CCTV-1 | `/live?n=1` |
| 3 | CCTV-5 | `/live?n=5` |
| 4 | CCTV-9 | `/live?n=9` |
| 5 | 打开 TVBox | `/launch?pkg=com.github.tvbox.osc` |

供电方面：

- 直接插 5V USB 电源最省心；
- 用充电宝也能供电，但注意很多充电宝在电流低于 100mA 时会自动关断；ESP32 长时间连 Wi-Fi 的电流通常能撑住，但具体看充电宝；
- 想用电池撑几个月甚至更久，得让 ESP32 深睡、按键唤醒，并且用普通轻触按键；触摸按键模块本身也有待机电流，不适合“一年续航”；
- 8 键电容触摸模块能用，但一定给它 3.3V 供电，输出直接接 GPIO；如果给它 5V，输出可能也是 5V，会损坏 ESP32 的 IO。

---

## 六、踩坑清单

1. **默认桌面不能只看系统设置**：这台电视根本没有相关菜单；ADB 写 preferred activity 后 PackageManager 显示成功，实际 HOME/开机仍然进优酷。一定要用 `dumpsys window` / `dumpsys activity` 看真实前台。
2. **不要强行停用系统桌面**：`pm clear`、`pm disable-user` 这类操作在无 root 的老电视上大概率没有权限，贸然禁用系统桌面还可能让电视没有桌面可用。
3. **logcat 为空就写文件**：这台机器的 logcat 基本没有内容，调试只能写 `/sdcard/*.log`。
4. **BOOT_COMPLETED 可能很晚**：这次约 90 多秒才到，Wi-Fi 状态广播约 22 秒就到了。要更早启动，多听网络广播。
5. **网络广播要限时**：只在开机后 5 分钟内响应，不然日常断网重连也会把 App 弹出来。
6. **`screencap` 截不到视频层**：SurfaceView 播放时截图是黑的，这是正常现象，不是播放失败。
7. **电视关机后网络全失效**：Wi-Fi、HTTP、ADB 都没有了，需要原遥控器或红外发射开机；只买红外接收头不够，还要发射模块/LED。
8. **HOME 键仍会回优酷**：开机自启已经实现，但 HOME 键还是系统的优酷桌面。如果想让 HOME 也回 TVPlay，需要额外做无障碍守护或 root，本文没做。

---

## 七、结语

最后这套方案的实际效果是：

- 开机 → 约 22 秒自动进入 TVPlay → 自动播放 CCTV-9；
- 不依赖电脑，也不依赖 PC 端聊天代理；
- 局域网 HTTP + UDP 发现，给后续 ESP32/ESP8266 实体遥控留好了接口；
- 没有 root，没有改系统分区，只用了自启动广播和一个普通 APK。

被老电视系统限制的时候，与其跟“默认桌面”较劲，不如换一个思路：**让 App 在开机广播时自己抢回前台**。至少在这台海尔 HRA920L 上，它成功了。

---

## 标签建议

`Android` `海尔电视` `YunOS` `TVPlay` `ESP32` `ESP8266` `ADB` `开机自启` `局域网遥控`

---

*本文为实际折腾记录，不同型号/固件的电视行为可能不同，操作前请确认自己能接受风险。*
