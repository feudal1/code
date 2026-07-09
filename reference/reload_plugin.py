import urllib.request
import json
import time

def call_tool(name, arguments=None):
    data = {
        'action': 'call_tool',
        'toolName': name,
        'suppressUserDialogs': True,
        'arguments': arguments or {}
    }
    req = urllib.request.Request(
        'http://127.0.0.1:8789/api/sw-command-bridge',
        data=json.dumps(data).encode(),
        headers={'Content-Type': 'application/json'}
    )
    return json.loads(urllib.request.urlopen(req).read())

print('热重载插件...')
result = call_tool('reload_plugin', {})
print(f'结果: {result.get("success")} - {result.get("message")}')

# 等待重载完成
print('\n等待插件重载...')
time.sleep(3)

# 检查版本
result = call_tool('get_plugin_host_info', {})
print(f'插件版本: {result.get("pluginVersion")}')
print(f'Core构建时间: {result.get("pluginCoreBuildTime")}')
