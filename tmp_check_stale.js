const { createRequire } = require('module');
const fs = require('fs');
const path = require('path');
const initSqlJs = require('./my_typescript/node_modules/sql.js');
(async () => {
  const SQL = await initSqlJs();
  const db = new SQL.Database(fs.readFileSync('E:/my_data/bom_workflow.db'));
  // Part BOM exports where excel missing OR excel newer than exported_at
  const r = db.exec(`
    SELECT id, assembly_display_name, excel_path, exported_at,
      (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=bom_exports.id) cnt
    FROM bom_exports
    WHERE LOWER(export_type)='喷漆单位零件bom'
    ORDER BY exported_at DESC LIMIT 40
  `);
  let stale=0, missing=0, ok=0;
  for (const row of r[0].values) {
    const excel = String(row[2]||'');
    const at = String(row[3]||'');
    const cnt = Number(row[4]||0);
    if (!excel || !fs.existsSync(excel)) {
      missing++;
      console.log('MISSING', row[0], row[1], cnt, excel);
      continue;
    }
    const mtime = fs.statSync(excel).mtime;
    const exported = new Date(at.replace(' ', 'T'));
    if (mtime.getTime() > exported.getTime() + 2000) {
      stale++;
      console.log('STALE', row[0], String(row[1]).slice(0,20), 'db='+cnt, 'excel', mtime.toISOString(), 'exported', at);
    } else ok++;
  }
  console.log({stale, missing, ok});

  // refresh records without matching part bom
  const refresh = new SQL.Database(fs.readFileSync('E:/my_data/assembly_refresh_records.db'));
  const rr = refresh.exec(`SELECT id, assembly_name, assembly_path FROM assembly_refresh_records ORDER BY id DESC LIMIT 20`);
  console.log('--- recent refresh without part bom items? ---');
  for (const row of rr[0].values) {
    const ap = String(row[2]||'').replace(/'/g,"''");
    const hit = db.exec(`
      SELECT e.id, e.export_type, (SELECT COUNT(*) FROM bom_export_items i WHERE i.export_id=e.id)
      FROM bom_exports e WHERE lower(e.assembly_path)=lower('${ap}')
        AND lower(e.export_type) in ('喷漆单位零件bom','喷漆')
      ORDER BY CASE lower(e.export_type) WHEN '喷漆单位零件bom' THEN 0 ELSE 1 END, e.exported_at DESC LIMIT 1`);
    const h = hit.length && hit[0].values[0] ? hit[0].values[0] : null;
    console.log(row[0], String(row[1]).slice(0,24), h ? (h[1]+' n='+h[2]) : 'NO EXPORT');
  }
})().catch(e => { console.error(e); process.exit(1); });
