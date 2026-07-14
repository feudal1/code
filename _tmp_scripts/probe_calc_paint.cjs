// Compute 喷漆件 for several assemblies using only DBs, compare to cached export
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

const CATEGORY_MAP = {
  '钣金件': '钣金',
  '管件': '方管',
  '机加件': '机加',
  '外购件': '外购',
  '组合件': '组合件',
  '其他': '其他',
  '喷漆': '喷漆',
  '装配体': '装配体',
};

function isPaintableBomRow({ category, isStainless, isPainted }) {
  // 对齐 1045 「装配体层级表 / 喷漆」规则（asm2bom.BuildPaintedDescendantBomRowsFromTree 简化版）
  switch (category) {
    case '钣金':
      if (!isStainless) return true;          // 钣金非不锈钢默认入
      return isPainted;                        // 不锈钢钣金需要标注
    case '方管':
    case '机加':
    case '外购':
      return isPainted;                        // 需要标注
    case '喷漆':
    case '装配体':
      return isPainted;                        // 喷漆/装配体需向量库标注
    case '组合件':
    case '其他':
    default:
      return false;                            // 组合件/其他：向量库标注在 painted_parts 表
  }
}

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pdd = new SQL.Database(fs.readFileSync('E:/my_data/part_drawing_dimensions.db'));
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const ar = new SQL.Database(fs.readFileSync('E:/my_data/assembly_refresh_records.db'));
  const bw = new SQL.Database(fs.readFileSync('E:/my_data/bom_workflow.db'));
  const pp = new SQL.Database(fs.readFileSync('E:/my_data/painted_parts_vector.db'));

  // pick a few assemblies
  const asmList = ar.exec("SELECT id, assembly_name, assembly_path FROM assembly_refresh_records ORDER BY first_refreshed_at DESC LIMIT 8")[0].values;

  for (const [id, name, asm] of asmList) {
    console.log(`\n===== ${name} | ${asm} =====`);

    // members
    const mem = pam.exec(`SELECT part_name, part_path FROM part_assembly_members WHERE LOWER(assembly_path) = LOWER('${asm.replace(/'/g, "''")}')`)[0].values;
    console.log(`  members: ${mem.length}`);

    const nameList = mem.map(m => `'${String(m[0]).replace(/'/g, "''")}'`).join(',');
    if (!nameList) { console.log('  skip: no members'); continue; }

    // join pdd
    const joinRes = pdd.exec(`SELECT part_name, category, is_stainless, is_painted, paint_color, spec_dimension, unfolded_dimension, quantity, part_path FROM part_drawing_dimensions WHERE part_name IN (${nameList})`);
    if (!joinRes.length) { console.log('  no rows in pdd for these members'); continue; }
    const join = joinRes[0].values;
    const partPaths = Array.from(new Set(join.map(v => String(v[8] ?? '').trim().toLowerCase()).filter(p => p)));
    const vectorMap = new Map();
    if (partPaths.length > 0) {
      const pathList = partPaths.map(p => `'${p.replace(/'/g, "''")}'`).join(',');
      const vres = pp.exec(`SELECT document_name, paint_color FROM painted_parts WHERE LOWER(file_path) IN (${pathList})`);
      const vectorHit = vres.length ? vres[0].values : [];
      for (const v of vectorHit) vectorMap.set(String(v[0]).trim().toLowerCase(), String(v[1] ?? ''));
    }

    const result = [];
    for (const [pname, rawCat, isStn, isPnt, paintCol, specDim, unfoldDim, qty, partPath] of join) {
      const cat = CATEGORY_MAP[String(rawCat ?? '').trim()] || String(rawCat ?? '').trim();
      const isStainless = Number(isStn ?? 0) === 1;
      const isPainted = Number(isPnt ?? 0) === 1;
      if (!isPaintableBomRow({ category: cat, isStainless, isPainted })) continue;
      const vecColor = vectorMap.get(String(pname).trim().toLowerCase());
      const color = String(paintCol ?? '').trim() || vecColor || '';
      result.push({ pname, cat, isStainless, isPainted, color, qty: Number(qty ?? 1) });
    }
    console.log(`  computed 喷漆件: ${result.length} 条`);
    for (const r of result.slice(0, 8)) console.log('    ', r);
    if (result.length > 8) console.log(`    ... +${result.length - 8} more`);

    // cached
    const wexpRes = bw.exec(`SELECT id, export_type, excel_path, exported_at FROM bom_exports WHERE LOWER(assembly_path) = LOWER('${asm.replace(/'/g, "''")}') ORDER BY id DESC`);
    const wexp = wexpRes.length ? wexpRes[0].values : [];
    console.log(`  cached exports: ${wexp.length} 条`);
    for (const v of wexp) {
      const ires = bw.exec(`SELECT part_name, category_group, paint_status, paint_color FROM bom_export_items WHERE export_id = ${v[0]}`);
      const items = ires.length ? ires[0].values : [];
      console.log(`    [${v[0]}] ${v[1]} (${items.length} items) - ${v[3]}`);
    }
  }
})();
