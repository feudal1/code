// Dump a few rows from part_drawing_dimensions to see the actual category values
const fs = require('fs');
const initSqlJs = require('E:/code/code/my_typescript/node_modules/sql.js');
const wasmPath = 'E:\\code\\code\\my_typescript\\node_modules\\sql.js\\dist\\sql-wasm.wasm';

(async () => {
  const SQL = await initSqlJs({ locateFile: () => wasmPath });
  const pdd = new SQL.Database(fs.readFileSync('E:/my_data/part_drawing_dimensions.db'));

  console.log('-- 20 sample rows of part_drawing_dimensions --');
  const r = pdd.exec("SELECT part_name, category, is_stainless, is_painted, paint_color, material_display, is_cut, spec_dimension FROM part_drawing_dimensions ORDER BY id DESC LIMIT 20");
  for (const v of r[0].values) console.log(v);

  console.log('\n-- distinct category values --');
  const r2 = pdd.exec("SELECT category, COUNT(*) AS c FROM part_drawing_dimensions GROUP BY category");
  for (const v of r2[0].values) console.log('  ', JSON.stringify(v[0]), '=', v[1]);

  console.log('\n-- distinct is_stainless / is_painted --');
  const r3 = pdd.exec("SELECT is_stainless, is_painted, COUNT(*) FROM part_drawing_dimensions GROUP BY is_stainless, is_painted");
  for (const v of r3[0].values) console.log('  is_stain=', v[0], 'is_paint=', v[1], 'count=', v[2]);

  console.log('\n-- distinct material_display samples (top 20) --');
  const r4 = pdd.exec("SELECT material_display, COUNT(*) FROM part_drawing_dimensions WHERE material_display IS NOT NULL AND material_display != '' GROUP BY material_display ORDER BY 2 DESC LIMIT 20");
  for (const v of r4[0].values) console.log('  ', JSON.stringify(v[0]), '=', v[1]);
})();
