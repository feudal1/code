// Probe: can we recursively walk subassemblies?
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pdd = new SQL.Database(fs.readFileSync('E:/my_data/part_drawing_dimensions.db'));
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const ar = new SQL.Database(fs.readFileSync('E:/my_data/assembly_refresh_records.db'));

  // 1) sample members of "移栽机8.3"
  const asm = 'E:\\cqh-图纸\\订单\\不知道谁的8.3\\移栽机8.3.SLDASM';
  const asmKey = asm.toLowerCase().replace(/'/g, "''");
  const topRes = pam.exec(`SELECT part_name, part_path, assembly_name FROM part_assembly_members WHERE LOWER(assembly_path) = '${asmKey}'`);
  if (!topRes.length) { console.log('no top members'); return; }
  console.log('top members:');
  for (const v of topRes[0].values) console.log('  ', v[0], '|', v[1], '|', v[2]);

  // 2) check if any top member is itself an assembly (path ends in .sldasm) and also has its own members
  console.log('\nchecking which top members are sub-assemblies (have their own member records):');
  const subAsmList = [];
  for (const [pname, ppath, aname] of topRes[0].values) {
    const isAsm = /\.sldasm$/i.test(String(ppath ?? ''));
    if (!isAsm) continue;
    const subRes = pam.exec(`SELECT part_name FROM part_assembly_members WHERE LOWER(assembly_name) = LOWER('${String(pname).replace(/'/g, "''")}')`);
    if (subRes.length && subRes[0].values.length > 0) {
      subAsmList.push({ pname, ppath, memberCount: subRes[0].values.length });
    }
  }
  console.log('sub-assemblies found:', subAsmList);

  // 3) check by assembly_name match
  console.log('\ncheck by assembly_name match:');
  const nameMatch = pam.exec(`SELECT assembly_name, COUNT(*) FROM part_assembly_members WHERE LOWER(assembly_name) IN (${topRes[0].values.map(v => `'${String(v[0]).toLowerCase().replace(/'/g, "''")}'`).join(',')}) GROUP BY assembly_name`);
  if (nameMatch.length) {
    for (const v of nameMatch[0].values) console.log('  ', v[0], 'has', v[1], 'sub-members');
  } else console.log('  none');

  // 4) does the 移栽机8.3 cached 喷漆 BOM have sub-assembly entries?
  const bw = new SQL.Database(fs.readFileSync('E:/my_data/bom_workflow.db'));
  const exp = bw.exec(`SELECT id, export_type, excel_path FROM bom_exports WHERE LOWER(assembly_path) = '${asmKey}' AND LOWER(export_type) IN ('喷漆','装配体层级表') ORDER BY id DESC LIMIT 1`);
  if (exp.length && exp[0].values.length) {
    const eid = exp[0].values[0][0];
    const items = bw.exec(`SELECT part_name, category_group, paint_color, quantity FROM bom_export_items WHERE export_id = ${eid} ORDER BY row_index`);
    console.log(`\n=== cached 喷漆 export #${eid} (${exp[0].values[0][1]}) ===`);
    if (items.length) for (const v of items[0].values) console.log('  ', v);
  }
})();
