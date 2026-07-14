// Compute 喷漆件 using full rules matching 1045 (1045 / asm2bom.BuildPaintedDescendantBomRowsFromTree)
// Rule recap:
//  - 钣金件 (category=钣金件): 默认入；is_stainless=1 时默认不入 (除非向量库标注)
//  - 方管 (管件), 组合件, 机加件, 外购件, 装配体, 喷漆: 需要向量库标注才入
//  - 顶层 = part_assembly_members(assembly_path=当前装配体)
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pdd = new SQL.Database(fs.readFileSync('E:/my_data/part_drawing_dimensions.db'));
  const pam = new SQL.Database(fs.readFileSync('E:/my_data/part_assembly_membership.db'));
  const pp  = new SQL.Database(fs.readFileSync('E:/my_data/painted_parts_vector.db'));
  const bw  = new SQL.Database(fs.readFileSync('E:/my_data/bom_workflow.db'));

  // 加载 painted_parts 索引（按 document_name / file_path）
  const ppRes = pp.exec(`SELECT document_name, file_path, paint_color FROM painted_parts`);
  const paintByName = new Map(); // doc_name (lowercase) -> paint_color
  const paintByPath = new Map(); // file_path (lowercase) -> paint_color
  if (ppRes.length) {
    for (const v of ppRes[0].values) {
      const name = String(v[0] ?? '').trim();
      const path = String(v[1] ?? '').trim();
      const color = String(v[2] ?? '').trim();
      if (name) paintByName.set(name.toLowerCase(), color);
      if (path) paintByPath.set(path.toLowerCase(), color);
    }
  }
  console.log(`painted_parts: ${paintByName.size} unique doc names, ${paintByPath.size} unique paths`);

  // 加载 assembly_name -> assembly_path 映射（用于子装配体递归）
  const ar = pam.exec(`SELECT assembly_name, assembly_path FROM assembly_registry`);
  const regByName = new Map();
  if (ar.length) for (const v of ar[0].values) regByName.set(String(v[0]).trim().toLowerCase(), String(v[1]).trim());

  // 用 pam.assembly_name 的全集，扩展 regByName（因为 pam 里有些子装配体没在 assembly_registry，但有 member 记录）
  const anRes = pam.exec(`SELECT DISTINCT assembly_name, assembly_path FROM part_assembly_members WHERE assembly_path != ''`);
  if (anRes.length) for (const v of anRes[0].values) {
    const n = String(v[0]).trim().toLowerCase();
    if (!regByName.has(n)) regByName.set(n, String(v[1]).trim());
  }
  console.log(`sub-assembly registry: ${regByName.size}`);

  // 缓存: 装配体名(小写) -> member rows (part_name, part_path)
  const memberCache = new Map();
  function getMembers(asmPath) {
    const key = asmPath.toLowerCase();
    if (memberCache.has(key)) return memberCache.get(key);
    const esc = asmPath.replace(/'/g, "''");
    const r = pam.exec(`SELECT part_name, part_path, assembly_name FROM part_assembly_members WHERE LOWER(assembly_path) = '${key.replace(/'/g, "''")}'`);
    const rows = r.length ? r[0].values.map(v => ({ part_name: String(v[0]), part_path: String(v[1] ?? ''), assembly_name: String(v[2] ?? '') })) : [];
    memberCache.set(key, rows);
    return rows;
  }

  // 缓存: 装配体顶层"包含 name+path" -> 是否被向量库标注
  function isPaintedByVector(partName, partPath) {
    const n = String(partName ?? '').trim().toLowerCase();
    const p = String(partPath ?? '').trim().toLowerCase();
    if (n && paintByName.has(n)) return paintByName.get(n);
    if (p && paintByPath.has(p)) return paintByPath.get(p);
    return null;
  }

  // 缓存: part_name -> pdd row
  const pddCache = new Map();
  function getPdd(partName) {
    const key = String(partName).trim().toLowerCase();
    if (pddCache.has(key)) return pddCache.get(key);
    const esc = String(partName).replace(/'/g, "''");
    const r = pdd.exec(`SELECT part_name, part_path, category, is_stainless, is_painted, paint_color, spec_dimension, unfolded_dimension, quantity FROM part_drawing_dimensions WHERE part_name = '${esc}'`);
    let row = null;
    if (r.length && r[0].values.length) {
      const v = r[0].values[0];
      row = {
        part_name: String(v[0]),
        part_path: String(v[1] ?? ''),
        category: String(v[2] ?? ''),
        is_stainless: Number(v[3] ?? 0) === 1,
        is_painted: Number(v[4] ?? 0) === 1,
        paint_color: String(v[5] ?? ''),
        spec_dimension: String(v[6] ?? ''),
        unfolded_dimension: String(v[7] ?? ''),
        quantity: Number(v[8] ?? 1) || 1,
      };
    }
    pddCache.set(key, row);
    return row;
  }

  // 喷漆件判定
  function isPaintable(partName, partPath) {
    const pdd = getPdd(partName);
    const cat = String(pdd?.category ?? '').trim();
    const isStainless = !!pdd?.is_stainless;
    const isPaintedFlag = !!pdd?.is_painted;
    const vecColor = isPaintedByVector(partName, partPath);
    if (cat === '钣金件') {
      if (!isStainless) return { ok: true, color: pdd?.paint_color || vecColor || '' };
      return vecColor ? { ok: true, color: vecColor } : null; // 不锈钢需向量库
    }
    if (cat === '管件' || cat === '组合件' || cat === '机加件' || cat === '外购件' || cat === '装配体' || cat === '喷漆') {
      if (vecColor) return { ok: true, color: vecColor };
      return null; // 需向量库标注
    }
    return null; // 其他（"其他"）不入
  }

  // 递归：收集该装配体下所有"应该入喷漆BOM"的项
  function collectPaintable(asmPath, seen, depth = 0) {
    if (depth > 8) return [];
    const members = getMembers(asmPath);
    const out = [];
    for (const m of members) {
      const key = m.part_name.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      const verdict = isPaintable(m.part_name, m.part_path);
      if (verdict?.ok) {
        out.push({ partName: m.part_name, partPath: m.part_path, color: verdict.color, qty: getPdd(m.part_name)?.quantity || 1 });
        continue;
      }
      // 零件未入表 → 如果是子装配体，递归
      if (/\.sldasm$/i.test(m.part_path)) {
        const subAsmPath = regByName.get(m.part_name.toLowerCase());
        if (subAsmPath) {
          const subSeen = new Set(seen); // 兄弟分支不互相干扰
          const inner = collectPaintable(subAsmPath, subSeen, depth + 1);
          if (inner.length > 0) { out.push(...inner); continue; }
        }
        // 子装配体本身没找到子件 → 按 1045 规则：把它自己作为一行（按它的 pdd 记录判定）
        const selfVerdict = isPaintable(m.part_name, m.part_path);
        if (selfVerdict?.ok) {
          out.push({ partName: m.part_name, partPath: m.part_path, color: selfVerdict.color, qty: getPdd(m.part_name)?.quantity || 1 });
        }
      }
    }
    return out;
  }

  // 测试
  const targets = [
    'E:\\cqh-图纸\\订单\\不知道谁的8.3\\移栽机8.3.SLDASM',
    'E:\\cqh-图纸\\订单\\不知道谁的8.3\\顶升移栽输送线800x2500x750H\\顶升移栽机构.SLDASM',
  ];

  // debug: check 1877.5装配中间杆
  console.log('\n--- debug 1877.5装配中间杆 ---');
  console.log('  paintByName.has =', paintByName.has('1877.5装配中间杆'));
  const probePath = 'E:\\cqh-图纸\\流水线-汇总\\滚筒输送\\动力800X2474中心距120\\动力800X2474X750中心距120\\1357.5装配中间杆\\1877.5装配中间杆.SLDASM';
  console.log('  paintByPath.has =', paintByPath.has(probePath.toLowerCase()));
  const pddRow = getPdd('1877.5装配中间杆');
  console.log('  pddRow =', pddRow);
  console.log('  isPaintable verdict =', isPaintable('1877.5装配中间杆', probePath));

  for (const asm of targets) {
    console.log('\n===== ', asm, ' =====');
    const seen = new Set();
    const rows = collectPaintable(asm, seen);
    console.log(`computed ${rows.length} paintable items:`);
    for (const r of rows) console.log('  ', r);
    const asmKey = asm.toLowerCase().replace(/'/g, "''");
    const cachedRes = bw.exec(`SELECT id, export_type, exported_at FROM bom_exports WHERE LOWER(assembly_path) = '${asmKey}' AND LOWER(export_type) IN ('喷漆','装配体层级表') ORDER BY id DESC LIMIT 1`);
    if (cachedRes.length && cachedRes[0].values.length) {
      const eid = cachedRes[0].values[0][0];
      const ci = bw.exec(`SELECT part_name, paint_color, quantity FROM bom_export_items WHERE export_id = ${eid} ORDER BY row_index`);
      const cachedRows = ci.length ? ci[0].values : [];
      console.log(`cached [${cachedRes[0].values[0][0]}] ${cachedRes[0].values[0][1]}: ${cachedRows.length} items`);
      for (const v of cachedRows) console.log('  ', v);
    } else {
      console.log('cached: (none)');
    }
  }
})();
