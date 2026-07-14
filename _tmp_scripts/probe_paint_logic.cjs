// Probe: try to compute 喷漆件 for one assembly, using only DBs (no SW)
const path = require('path');
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });

  function openDb(p) {
    const buf = fs.readFileSync(p);
    return new SQL.Database(buf);
  }

  const pdd = openDb('E:/my_data/part_drawing_dimensions.db');
  const pam = openDb('E:/my_data/part_assembly_membership.db');
  const ar = openDb('E:/my_data/assembly_refresh_records.db');

  // pick first assembly from assembly_refresh_records
  const r = ar.exec("SELECT id, assembly_name, assembly_path FROM assembly_refresh_records ORDER BY first_refreshed_at DESC LIMIT 5");
  console.log('-- 5 most recent assemblies --');
  for (const row of r[0].values) console.log(' ', row[0], '|', row[1], '|', row[2]);

  // use the first one for deep-dive
  const targetAsm = r[0].values[0][2];
  const targetAsmName = r[0].values[0][1];
  console.log('\n>>> target:', targetAsmName, targetAsm);

  // members
  const mem = pam.exec(`SELECT part_name, part_path, drw_path FROM part_assembly_members WHERE LOWER(assembly_path) = LOWER('${targetAsm.replace(/'/g, "''")}')`);
  console.log('  members found:', mem[0].values.length);
  const memberNames = new Set();
  for (const v of mem[0].values) memberNames.add(String(v[0]).trim());
  console.log('  sample members:', Array.from(memberNames).slice(0, 8));

  // join: part_drawing_dimensions where part_name in members
  const nameList = Array.from(memberNames).map(n => `'${n.replace(/'/g, "''")}'`).join(',');
  if (!nameList) { console.log('  no members'); return; }
  const join = pdd.exec(`SELECT part_name, category, is_stainless, is_painted, paint_color, spec_dimension, unfolded_dimension, quantity, part_path FROM part_drawing_dimensions WHERE part_name IN (${nameList})`);
  console.log('  joined rows:', join[0].values.length);
  // group by category / paint
  const buckets = { sheetMetal_paint: 0, sheetMetal_stainless_paint: 0, sheetMetal_notPaint: 0, mach_paint: 0, mach_notPaint: 0, purchase_paint: 0, purchase_notPaint: 0, asm_paint: 0, asm_notPaint: 0, other: 0 };
  for (const v of join[0].values) {
    const cat = String(v[1] ?? '').trim();
    const isStainless = Number(v[2] ?? 0) === 1;
    const isPainted = Number(v[3] ?? 0) === 1;
    if (cat === '钣金') {
      if (isStainless) buckets.sheetMetal_stainless_paint += isPainted ? 1 : 0;
      else buckets.sheetMetal_paint++;
    } else if (cat === '机加') buckets.mach_paint += isPainted ? 1 : 0;
    else if (cat === '外购') buckets.purchase_paint += isPainted ? 1 : 0;
    else if (cat === '装配体' || cat === '喷漆') buckets.asm_paint += isPainted ? 1 : 0;
    else buckets.other++;
  }
  console.log('  buckets:', buckets);

  // also check bom_workflow.db for comparison
  const bw = openDb('E:/my_data/bom_workflow.db');
  const wexp = bw.exec(`SELECT id, export_type, excel_path, exported_at FROM bom_exports WHERE LOWER(assembly_path) = LOWER('${targetAsm.replace(/'/g, "''")}')`);
  console.log('\n-- bom_workflow.db cached exports for this assembly --');
  for (const v of wexp[0].values) console.log(' ', v[0], '|', v[1], '|', v[2], '|', v[3]);
  if (wexp[0].values.length > 0) {
    const eid = wexp[0].values[0][0];
    const wi = bw.exec(`SELECT COUNT(*) FROM bom_export_items WHERE export_id = ${eid}`);
    console.log('  cached items in that export:', wi[0].values[0][0]);
  } else {
    console.log('  (no cached export for this assembly)');
  }
})().catch(e => { console.error(e); process.exit(1); });
