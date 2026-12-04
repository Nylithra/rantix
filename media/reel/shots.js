// node shots.js <çıktı-klasörü> t1 t2 ...  → önizleme kareleri
const { chromium } = require('playwright');
const path = require('path');
(async () => {
  const [out, ...ts] = process.argv.slice(2);
  const b = await chromium.launch();
  const p = await b.newPage({ viewport: { width: 540, height: 960 }, deviceScaleFactor: 1 });
  await p.goto('file://' + path.resolve(__dirname, 'reel.html'));
  await p.evaluate(() => document.fonts.ready);
  for (const t of ts) {
    await p.evaluate(t => render(t), +t);
    await p.screenshot({ path: `${out}/s_${t}.png` });
  }
  await b.close();
})();
