// Paste into a Shopify store tab: crawls every product page for CAD links.
// Results in window._cad (array), progress window._done / window._total, finished window._fin.
(async () => {
  let all = [];
  for (let p = 1; p < 40; p++) {
    const j = await (await fetch(`/products.json?limit=250&page=${p}`)).json();
    if (!j.products.length) break;
    all.push(...j.products);
  }
  const todo = all.filter(x => !/^ships from sydney/i.test(x.title));
  window._total = todo.length; window._cad = []; window._done = 0;
  const rx = /href=["']([^"']+)["']/g;
  const isCad = u => /\.(step|stp|zip|x_t|sldprt|sldasm)(\?|$)/i.test(u) || /cad\.onshape\.com\/documents/i.test(u);
  let i = 0;
  async function worker() {
    while (i < todo.length) {
      const x = todo[i++];
      try {
        const t = await (await fetch('/products/' + x.handle)).text();
        const src = t + (x.body_html || '');
        const links = [...new Set([...src.matchAll(rx)].map(m => m[1].replace(/&amp;/g, '&')).filter(isCad))]
          .map(u => u.startsWith('//') ? 'https:' + u : u);
        window._cad.push({ h: x.handle, t: x.title, pt: x.product_type, tags: x.tags,
          skus: x.variants.map(v => [v.sku, v.title]), cad: links });
      } catch (e) { window._cad.push({ h: x.handle, err: String(e) }); }
      window._done++;
    }
  }
  await Promise.all([worker(), worker(), worker(), worker()]);
  window._fin = true;
})();
'started';
