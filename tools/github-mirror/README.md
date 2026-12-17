# GitHub 镜像（Gitee → GitHub）

把 `E:\code` 下的本地仓库（Gitee `feudal_1` 名下）镜像到 GitHub 个人账号 `feudal1`，同名仓库。

## 同步

```powershell
powershell -File E:\code\tools\github-mirror\sync-github.ps1
```

可以反复运行，做增量同步。

- GitHub 上缺的仓库会用 Gitee 的可见性/描述自动创建；
- 每个仓库会加一个 `github` remote（`https://github.com/feudal1/<name>.git`，个别大仓库用 SSH，见下）；
- 先推 Gitee 的默认分支（决定 GitHub 默认分支），再推全部分支和 tag；
- 只做普通 push，**不 force**。Gitee 上发生过历史重写（force push）时，GitHub 镜像会推失败，需要手工处理；
- 脚本只同步 `E:\code` 下本地已有的克隆 + 超级仓库 `code` 本体；Gitee 上更早的、本地没有克隆的仓库不在范围内。

参数：

| 参数 | 作用 |
|------|------|
| `-SkipPush` | 只建仓库，不推代码 |
| `-MaxBlockMinutes`（默认 100） | 被 GitHub 内容创建限流时最多等多久（分钟） |
| `-StopOnBlock` | 遇到建库限流立刻停下（配合重复运行） |
| `-FixMeta` | 把 Gitee 的可见性/描述同步到 GitHub 已有仓库 |
| `-SkipCreate` | 跳过 GitHub 上还没有的仓库，只推已存在的 |

## 校验

```powershell
powershell -File E:\code\tools\github-mirror\verify-github.ps1
```

只读校验（GitHub API GET + `git ls-remote`）：逐个仓库比对可见性、默认分支、全部分支/tag 的 SHA 与本地是否一致。`-NoRefCheck` 跳过 refs 对比，`-Limit N` 只查前 N 个，`-Only name1,name2` 只查指定仓库；GitHub 上多出来的分支（例如 Gitee 有、本地没拉的分支）只提示，不算失败。

## 可见性规则

- 默认与 Gitee 保持一致（Gitee 私有 → GitHub 私有）；
- 以下是**强制私有**，不管 Gitee 怎么设置都不会公开：`stock-sim-qqbot`、`qqbot-android`、`private-data`、`solidgai`、`as`；
- 查不到 Gitee 元数据的仓库按私密处理；
- 除非显式传 `-FixMeta`，脚本发现 GitHub 现有仓库可见性和期望不一致时只打印警告，**不会自动改可见性**。

## 前置条件

- `git` 已安装，且 git credential 里有 `https://github.com` 的 token（账号 `feudal1`，需要 `repo` scope）；
- `E:\code\gitee_token.txt` 第二行是 Gitee token（用于读取仓库可见性/默认分支/描述）。

## 注意

- GitHub 有触发「内容创建」二级限流时，建库会返回 403 `secondary rate limit`（实测短时间连建到约 10 个仓库就会触发）；sync 脚本默认等待重试，`-StopOnBlock` 则立即停。
- 本机 git 全局配置了 `http://127.0.0.1:7890` 代理，代理和直连都可能碰到 `schannel: ... SSL/TLS connection failed` 或 `Connection was reset`。两个脚本都会重试并交替使用配置的代理 / 直连（`-c http.proxy= -c https.proxy=`）。
- `feudalworld-assets`（约 916 MiB）的 HTTPS 推送反复被 reset，改走 SSH（`ssh.github.com:443`）。该仓库加了一个写权限的 deploy key（title 形如 `feudal-mirror-local <主机名>`，对应当前机器的 `~/.ssh/id_ed25519`）。仓库名在脚本顶部的 `$SshRepos` 里；其他仓库仍走 HTTPS。
- GitHub 单文件 >100MB 会被拒；单次 push 超过 2GB 会被拒；仓库建议保持在 1GB 以下。
- 若某个仓库推失败，看脚本输出的 `push(def=,all=,tags=)` 状态，再单独排查。
