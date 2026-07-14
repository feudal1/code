// Probe: is 1877.5装配中间杆 actually in painted_parts? what's the format?
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pp = new SQL.Database(fs.readFileSync('E:/my_data/painted_parts_vector.db'));

  console.log('-- top 5 painted_parts samples --');
  const r = pp.exec(`SELECT document_name, file_path, doc_type, paint_color, embed_text FROM painted_parts LIMIT 5`);
  if (r.length) for (const v of r[0].values) console.log(v);

  console.log('\n-- search 1877.5装配中间杆 --');
  const esc = "1877.5装配中间杆".replace(/'/g, "''");
  const r2 = pp.exec(`SELECT document_name, file_path, paint_color FROM painted_parts WHERE document_name LIKE '%1877%' OR document_name LIKE '%装配中间杆%' OR file_path LIKE '%1877%'`);
  if (r2.length) for (const v of r2[0].values) console.log(v);
  else console.log('  (no match)');

  console.log('\n-- 查所有 document_name 长度 >= 5 的不同 doc_type 分布 --');
  const r3 = pp.exec(`SELECT doc_type, COUNT(*) FROM painted_parts GROUP BY doc_type`);
  if (r3.length) for (const v of r3[0].values) console.log('  doc_type=' + v[0] + ' count=' + v[1]);

  console.log('\n-- 查 1877.5 / 581动力前后支撑h600 / 800动力前后支撑h750 是否在 painted_parts --');
  for (const name of ['1877.5装配中间杆', '581动力前后支撑h600', '800动力前后支撑h750', 'W800xL1805xH750底座配合', '装配中间杆1274.5', '装配中间杆1203']) {
    const esc = name.replace(/'/g, "''");
    const r = pp.exec(`SELECT document_name, file_path, paint_color FROM painted_parts WHERE document_name = '${esc}' OR file_path LIKE '%${esc}%'`);
    if (r.length && r[0].values.length) {
      console.log('  ' + name + ':');
      for (const v of r[0].values) console.log('    ', v);
    } else {
      console.log('  ' + name + ': (no direct match)');
    }
  }

  console.log('\n-- 查 1877.5装配中间杆 这个文件路径 --');
  const r4 = pp.exec(`SELECT document_name, file_path, paint_color FROM painted_parts WHERE file_path LIKE '%1877.5%' OR file_path LIKE '%装配中间杆%'`);
  if (r4.length) for (const v of r4[0].values) console.log('  ', v);
})();
