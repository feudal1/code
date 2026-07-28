const fs = require('fs');
const path = require('path');
const { createRequire } = require('module');
const initSqlJs = require('./my_typescript/node_modules/sql.js');
(async () => {
  const SQL = await initSqlJs();
  const refresh = new SQL.Database(fs.readFileSync('E:/my_data/assembly_refresh_records.db'));
  const r = refresh.exec(`SELECT id, assembly_name, assembly_path FROM assembly_refresh_records WHERE id=55 OR assembly_name LIKE '%M29-1000%' OR assembly_name LIKE '%箱体%'`);
  for (const row of (r[0]?.values||[])) {
    const ap = String(row[2]);
    const dir = path.dirname(ap);
    const base = path.basename(ap, path.extname(ap));
    const candidates = [
      path.join(dir, '钣金', base + '_零件BOM.xlsx'),
      path.join(dir, '钣金', base + '_喷漆.xlsx'),
    ];
    console.log('id', row[0], row[1]);
    console.log('  path', ap);
    for (const c of candidates) console.log(' ', fs.existsSync(c) ? 'YES' : 'NO ', c);
  }
  const bom = new SQL.Database(fs.readFileSync('E:/my_data/bom_workflow.db'));
  const b = bom.exec(`SELECT id, export_type, assembly_path, excel_path, (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=bom_exports.id) FROM bom_exports WHERE assembly_path LIKE '%M29-1000%' OR assembly_display_name LIKE '%M29-1000%' OR assembly_display_name LIKE '%箱体%'`);
  console.log('bom hits', b[0]?.values?.length||0);
  for (const row of (b[0]?.values||[])) console.log(row);
})().catch(e=>{console.error(e);process.exit(1)});
