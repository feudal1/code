const { createRequire } = require('module');
const fs = require('fs');
const initSqlJs = require('./my_typescript/node_modules/sql.js');
(async () => {
  const SQL = await initSqlJs();
  const db = new SQL.Database(fs.readFileSync('E:/my_data/bom_workflow.db'));
  const empty = db.exec(`
    SELECT e.id, e.export_type, e.assembly_display_name, e.excel_path, e.exported_at,
           (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=e.id) AS cnt
    FROM bom_exports e
    WHERE (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=e.id)=0
      AND LOWER(e.export_type) IN ('喷漆','喷漆单位零件bom','装配体层级表')
    ORDER BY e.id DESC
  `);
  console.log('empty exports:', empty.length ? empty[0].values.length : 0);
  if (empty.length) for (const row of empty[0].values) {
    console.log(JSON.stringify({id:row[0], type:row[1], name:row[2], excel:row[3], at:row[4], cnt:row[5]}, null, 0));
  }
  // assemblies with both types: compare counts and dates
  const both = db.exec(`
    SELECT a.assembly_path,
      a.id aid, a.export_type atype, a.exported_at aat,
      (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=a.id) acnt,
      b.id bid, b.export_type btype, b.exported_at bat,
      (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=b.id) bcnt
    FROM bom_exports a
    JOIN bom_exports b ON lower(a.assembly_path)=lower(b.assembly_path)
    WHERE lower(a.export_type)='喷漆单位零件bom' AND lower(b.export_type)='喷漆'
    ORDER BY a.exported_at DESC LIMIT 20
  `);
  console.log('--- both types ---');
  if (both.length) for (const row of both[0].values) {
    console.log(String(row[0]).split(/[/\\\\]/).pop(), 'part', row[1], 'n='+row[4], row[3], '| paint', row[5], 'n='+row[8], row[7]);
  }
})().catch(e => { console.error(e); process.exit(1); });
