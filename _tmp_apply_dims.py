# -*- coding: utf-8 -*-
"""按参考图给当前 CAD 图纸(六角阶梯轴)创建 8 个尺寸标注。坐标取自 read_model_geometry 实测值。"""
import json, urllib.request

geo = json.load(open('E:/code/code/_tmp_geo.json', encoding='utf-8'))
G = {g['id']: g for g in geo['geometries']}

def pt(g, which):
    return g[which]

hex_left_x  = G['393']['start'][0]           # 3832.97 六角段左侧外棱线
hex_right_x = G['396']['start'][0]           # 3860.68 六角段右侧外棱线
hex_top_y   = G['392']['start'][1]           # 1397.96
hex_bot_y   = G['391']['start'][1]           # 1302.96 (轴肩)
shaft_left_x  = G['38D']['start'][0]         # 3836.83
shaft_right_x = G['38E']['start'][0]         # 3856.83
shaft_bot_y   = G['399']['start'][1]         # 1182.96
m12_right_x = G['3A7']['start'][0]           # 3852.83
m12_left_x  = G['3A8']['start'][0]           # 3840.83
m12_bot_y   = G['3A9']['start'][1]           # 1373.96
m16_left_x  = G['3A4']['start'][0]           # 3838.83
m16_right_x = G['3A5']['start'][0]           # 3854.83
m16_top_y   = G['3A6']['start'][1]           # 1214.96
hexflat_top_y = G['3B1']['start'][1]         # 1449.26 顶视六角上边
hexflat_bot_y = G['3AE']['start'][1]         # 1425.26 顶视六角下边
hexcx = G['3AA']['center'][0]                # 3844.59 顶视中心

PI2 = 1.5707963267948966
left_dim_x  = hex_left_x - 15.5
right_dim_x = hex_right_x + 10.0
phi_dim_x   = right_dim_x + 15.5
shaft_mid_y = (hex_bot_y + shaft_bot_y) / 2.0

def lin(text, p1, p2, dlp, rot, **kw):
    g = {"text": text, "entityType": "RotatedDimension", "dimRotation": rot,
         "defPoints": [[p1[0], p1[1], 0.0], [p2[0], p2[1], 0.0]],
         "dimLinePoint": [dlp[0], dlp[1], 0.0]}
    g.update(kw)
    return g

groups = [
    # 左侧：95(六角段长) / 120(轴段长)
    lin("95",  (hex_left_x, hex_top_y), (hex_left_x, hex_bot_y), (left_dim_x, (hex_top_y+hex_bot_y)/2), PI2),
    lin("120", (shaft_left_x, hex_bot_y), (shaft_left_x, shaft_bot_y), (left_dim_x, shaft_mid_y), PI2),
    # 右侧：24(M12孔深) / 32(M16螺纹长)
    lin("24",  (m12_right_x, hex_top_y), (m12_right_x, m12_bot_y), (right_dim_x, (hex_top_y+m12_bot_y)/2), PI2),
    lin("32",  (m16_right_x, m16_top_y), (m16_right_x, shaft_bot_y), (right_dim_x, (m16_top_y+shaft_bot_y)/2), PI2),
    # 右侧水平：Φ20 公差 -0.03/-0.05
    lin("%%c20", (shaft_left_x, shaft_mid_y), (shaft_right_x, shaft_mid_y), (phi_dim_x, shaft_mid_y), 0.0,
        textOverride=True, hasTolerance=True, toleranceUpper=-0.03, toleranceLower=-0.05),
    # 上方：M12 螺纹规格(横跨螺纹大径线) / 下方：M16
    lin("M12", (m12_left_x, m12_bot_y), (m12_right_x, m12_bot_y), (hexcx, hex_top_y + 9.5), 0.0),
    lin("M16", (m16_left_x, shaft_bot_y), (m16_right_x, shaft_bot_y), (hexcx, shaft_bot_y - 12.5), 0.0),
    # 顶视图：S24 对边距(竖直, 上边->下边)
    lin("S24", (hexcx, hexflat_top_y), (hexcx, hexflat_bot_y), (hex_right_x + 5.8, (hexflat_top_y+hexflat_bot_y)/2), PI2,
        textOverride=True),
]

req = {"action": "apply_pattern_annotations", "groups": groups}
# 当前部署的 loader 旧版不转发未识别 action 的请求体，走 execute_command 兼容通道：
# 核心会从 documentPath 字段解析出 {groups:[...]}（见 ExecuteApplyPatternAnnotations 回退分支）。
req = {"action": "execute_command", "commandName": "apply_pattern_annotations",
       "documentPath": json.dumps(req, ensure_ascii=False)}
body = json.dumps(req).encode('utf-8')
r = urllib.request.Request('http://127.0.0.1:8792/', data=body, headers={'Content-Type': 'application/json'})
resp = json.load(urllib.request.urlopen(r, timeout=120))
print(json.dumps(resp, ensure_ascii=False))
