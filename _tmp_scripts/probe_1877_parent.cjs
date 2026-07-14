const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:/code/code/my_typescript/node_modules/sql.js/dist/sql-wasm.wasm';
(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const r = pam.exec("SELECT assembly_name, assembly_path FROM part_assembly_members WHERE part_name = '1877.5装配中间杆'");
  if (r.length) for (const v of r[0].values) console.log('parent:', v[0], '|', v[1]);
  else console.log('(no parent)');
  const r2 = pam.exec("SELECT assembly_name, assembly_path FROM part_assembly_members WHERE part_name LIKE '%1877.5%'");
  if (r2.length) for (const v of r2[0].values) console.log('  like:', v[0], '|', v[1]);
  else console.log('  (no part_name like 1877.5)');
})();
