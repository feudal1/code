const fs = require("fs");
const p = "csharp_sw/sw_plugin/Services/CommandBridgeServer.cs";
let s = fs.readFileSync(p, "utf8");
const block1 = `\n            if (string.Equals(rawAction, "debug_feudal3d_tessellate", StringComparison.OrdinalIgnoreCase))\n            {\n                return DebugFeudal3dTessellateBridge();\n            }\n`;
const block2 = `\n            if (string.Equals(actionName, "debug_feudal3d_tessellate", StringComparison.OrdinalIgnoreCase))\n            {\n                return DebugFeudal3dTessellateBridge();\n            }\n`;
const block3 = `                new BridgeActionInfo\n                {\n                    Name = "debug_feudal3d_tessellate",\n                    Description = "（临时诊断）探测 ITessellation 网格化返回形态"\n                },\n`;
let n = 0;
for (const b of [block1, block2, block3]) {
  if (s.includes(b)) { s = s.split(b).join(""); n++; }
}
fs.writeFileSync(p, s);
console.log("removed blocks:", n);
