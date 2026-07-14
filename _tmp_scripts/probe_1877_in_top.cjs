const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:/code/code/my_typescript/node_modules/sql.js/dist/sql-wasm.wasm';
(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));

  const asm = 'E:\\cqh-图纸\\订单\\不知道谁的8.3\\移栽机8.3.SLDASM';
  const key = asm.toLowerCase();
  const r = pam.exec(`SELECT part_name, LENGTH(part_name), part_path FROM part_assembly_members WHERE LOWER(assembly_path) = '${key.replace(/'/g, "''")}' AND part_name LIKE '%1877%'`);
  if (r.length && r[0].values.length) {
    for (const v of r[0].values) console.log('match:', JSON.stringify(v));
  } else {
    console.log('no match in top members for 1877');
  }

  // 列出包含 "装配中间" / "动力前后" 的 top members
  const r2 = pam.exec(`SELECT part_name, part_path FROM part_assembly_members WHERE LOWER(assembly_path) = '${key.replace(/'/g, "''")}' AND (part_name LIKE '%装配中间%' OR part_name LIKE '%动力前后支撑%' OR part_name LIKE '%W800xL1805%')`);
  if (r2.length && r2[0].values.length) {
    for (const v of r2[0].values) console.log('partial match:', v[0], '|', v[1]);
  } else {
    console.log('no partial match');
  }
})();
