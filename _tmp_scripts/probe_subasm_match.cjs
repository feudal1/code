// Probe: are sub-assembly names like 1877.5装配中间杆 tracked anywhere?
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const pdd = new SQL.Database(fs.readFileSync('E:/my_data/part_drawing_dimensions.db'));
  const ar = new SQL.Database(fs.readFileSync('E:/my_data/assembly_refresh_records.db'));

  const subAsmNames = [
    '1877.5装配中间杆',
    '581动力前后支撑h600',
    '800动力前后支撑h750',
    'W800xL1805xH750底座配合',
    '装配中间杆1274.5',
    '装配中间杆1203',
  ];

  console.log('-- 查这些"子装配体名"在 pam.part_assembly_members.assembly_name 字段里的出现 --');
  for (const n of subAsmNames) {
    const esc = n.replace(/'/g, "''");
    const res = pam.exec(`SELECT COUNT(*) AS c, MAX(assembly_path) AS p FROM part_assembly_members WHERE LOWER(assembly_name) = LOWER('${esc}')`);
    const c = res.length ? res[0].values[0][0] : 0;
    const p = res.length ? res[0].values[0][1] : '';
    console.log(`  ${n}: ${c} 条记录，path = ${p || '(空)'}`);

    // 也在 pdd 里查
    const pdres = pdd.exec(`SELECT part_name, part_path, category, is_painted FROM part_drawing_dimensions WHERE part_name = '${esc}'`);
    if (pdres.length && pdres[0].values.length) {
      console.log(`     pdd: ${JSON.stringify(pdres[0].values[0])}`);
    } else {
      console.log(`     pdd: (无此零件记录)`);
    }
  }

  console.log('\n-- 查 assembly_registry 表里的所有装配体名 --');
  const rr = pam.exec(`SELECT assembly_name, assembly_path FROM assembly_registry ORDER BY id DESC LIMIT 20`);
  if (rr.length) for (const v of rr[0].values) console.log('  ', v[0], '|', v[1]);

  console.log('\n-- 查这些子装配体在 assembly_refresh_records 是否有 --');
  for (const n of subAsmNames) {
    const esc = n.replace(/'/g, "''");
    const res = ar.exec(`SELECT id, assembly_path FROM assembly_refresh_records WHERE LOWER(assembly_name) = LOWER('${esc}')`);
    const cnt = res.length ? res[0].values.length : 0;
    console.log(`  ${n}: ${cnt} records`);
  }
})();
