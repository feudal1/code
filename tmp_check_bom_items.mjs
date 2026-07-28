import { createRequire } from "node:module";
import { readFileSync } from "node:fs";
const require = createRequire(import.meta.url);
const initSqlJs = require("./my_typescript/node_modules/sql.js");
const SQL = await initSqlJs();
const db = new SQL.Database(readFileSync("E:/my_data/bom_workflow.db"));
const r = db.exec(`
  SELECT id, export_type, assembly_display_name, exported_at,
         assembly_path, excel_path,
         (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id = bom_exports.id) AS item_count
  FROM bom_exports
  WHERE LOWER(export_type) IN ('喷漆', '喷漆单位零件bom', '装配体层级表')
  ORDER BY exported_at DESC, id DESC
  LIMIT 20
`);
console.log(JSON.stringify(r, null, 2));
