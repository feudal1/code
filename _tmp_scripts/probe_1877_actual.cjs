const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:/code/code/my_typescript/node_modules/sql.js/dist/sql-wasm.wasm';
(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const r = pam.exec("SELECT part_name, assembly_name, assembly_path, LENGTH(part_name), HEX(part_name) FROM part_assembly_members WHERE part_name LIKE '%1877.5%'");
  if (r.length) for (const v of r[0].values) console.log(v);
})();
