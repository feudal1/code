// Probe schema for several DBs (using sql.js like chat-proxy does)
const path = require('path');
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
// __dirname = E:\code\code\_tmp_scripts ; my_typescript/node_modules is sibling
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';
console.log('# probe running, wasm =', wasmPath, 'exists?', fs.existsSync(wasmPath));

const targets = [
  'E:/my_data/bom_workflow.db',
  'E:/my_data/part_drawing_dimensions.db',
  'E:/my_data/part_assembly_membership.db',
  'E:/my_data/painted_parts_vector.db',
  'E:/my_data/topology_labels.db',
  'E:/my_data/assembly_refresh_records.db',
];

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  for (const target of targets) {
    console.log('\n==========', target, '==========');
    if (!fs.existsSync(target)) { console.log('  (file not found)'); continue; }
    let db;
    try {
      const buf = fs.readFileSync(target);
      if (!buf.length) { console.log('  (empty file)'); continue; }
      db = new SQL.Database(buf);
    } catch (e) {
      console.log('  open failed:', e.message);
      continue;
    }
    let tables = [];
    try {
      const r = db.exec("SELECT name, type FROM sqlite_master WHERE type='table' ORDER BY name");
      // sql.js: r = [{ columns: ['name','type'], values: [[<name>,<type>], ...] }]
      tables = r.length ? r[0].values.map(row => row[0]) : [];
    } catch (e) {
      console.log('  list tables failed:', e.message);
    }
    for (const tName of tables) {
      try {
        const cols = db.exec(`PRAGMA table_info(${tName})`);
        const cnt = db.exec(`SELECT COUNT(*) FROM ${tName}`);
        const rowCount = cnt.length && cnt[0].values.length ? Number(cnt[0].values[0][0]) : 0;
        console.log(`  -- ${tName} (rows=${rowCount}) --`);
        if (cols.length) {
          for (const c of cols[0].values) {
            console.log(`     ${c[1]}  ${c[2]}${c[5] ? ' PK' : ''}`);
          }
        }
      } catch (e) {
        console.log(`  -- ${tName} -- probe failed: ${e.message}`);
      }
    }
    db.close();
  }
})().catch(e => { console.error(e); process.exit(1); });

