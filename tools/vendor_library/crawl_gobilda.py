"""Crawl every goBILDA product page from the sitemap: title, breadcrumb categories, SKU, CAD zip link.
Pages are cached in crawl/gobilda_cache so the crawl can resume.

    python crawl_gobilda.py crawl/gobilda.json"""
import hashlib, html, json, os, re, sys, time
from urllib.request import Request, urlopen

UA = {"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"}
CACHE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "crawl", "gobilda_cache")
os.makedirs(CACHE, exist_ok=True)


def get(url):
    f = os.path.join(CACHE, hashlib.sha1(url.encode()).hexdigest() + ".html")
    if os.path.exists(f):
        return open(f, encoding="utf-8").read()
    for attempt in range(3):
        try:
            with urlopen(Request(url, headers=UA), timeout=60) as r:
                text = r.read().decode("utf-8", "replace")
            open(f, "w", encoding="utf-8").write(text)
            time.sleep(0.4)
            return text
        except Exception:
            time.sleep(3 + attempt * 5)
    return ""


sitemap = get("https://www.gobilda.com/xmlsitemap.php?type=products&page=1")
urls = []
for loc in re.findall(r"<loc>([^<]+)</loc>", sitemap):
    loc = html.unescape(loc)
    if loc.startswith("https://www.gobilda.com/") and loc.endswith("/") and "/product_images/" not in loc:
        urls.append(loc)
urls = sorted(set(urls))
print(f"{len(urls)} product urls", file=sys.stderr)

out = []
for i, u in enumerate(urls, 1):
    p = get(u)
    if not p:
        continue
    t = re.search(r"<title>([^<]*)", p)
    title = html.unescape(t.group(1)).split(" | ")[0].strip() if t else u
    zipm = re.search(r'href="(/content/step_files/([^"]+?)\.zip)"', p)
    crumbs = [html.unescape(c).strip() for c in re.findall(r'<li class="breadcrumb[^"]*"[^>]*>.*?<span[^>]*>([^<]+)</span>', p, re.S)]
    sku = re.search(r'data-product-sku[^>]*>\s*([0-9A-Za-z-]+)', p)
    out.append({"url": u, "title": title, "crumbs": crumbs, "sku": (sku.group(1) if sku else (zipm.group(2) if zipm else None)),
                "cad": "https://www.gobilda.com" + zipm.group(1) if zipm else None})
    if i % 50 == 0:
        print(f"{i}/{len(urls)}", file=sys.stderr)
        json.dump(out, open(sys.argv[1], "w", encoding="utf-8"), indent=1)
json.dump(out, open(sys.argv[1], "w", encoding="utf-8"), indent=1)
print(f"done: {len(out)} products, {sum(1 for o in out if o['cad'])} with CAD", file=sys.stderr)
