const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:/code/code/my_typescript/node_modules/sql.js/dist/sql-wasm.wasm';
(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const r = pam.exec("SELECT assembly_name, assembly_path, LENGTH(assembly_path) FROM part_assembly_members WHERE part_name = '1877.5装配中间杆'");
  if (r.length) for (const v of r[0].values) console.log('parent (exact):', v[0], '|', v[1], '| len=', v[2]);

  // 反向：列出「移栽机8.3」在 pam 表里的所有 assembly_path 写法
  const r2 = pam.exec("SELECT DISTINCT assembly_path FROM part_assembly_members WHERE assembly_name = '移栽机8.3'");
  if (r2.length) for (const v of r2[0].values) console.log('移栽机8.3 path variants:', v[0]);

  const r3 = pam.exec("SELECT DISTINCT assembly_path FROM part_assembly_members WHERE assembly_name LIKE '%移栽机8.3%'");
  if (r3.length) for (const v of r3[0].values) console.log('移栽机8.3-like variants:', v[0]);
})();
