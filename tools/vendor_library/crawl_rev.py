"""All REV products from the sitemap; for each SKU, find CAD by checking the predictable content/cad URLs.
Product pages give the name; pages are cached in crawl/rev_cache.

    python crawl_rev.py crawl/rev.json"""
import hashlib, html, json, os, re, sys, time
from urllib.request import Request, urlopen
from urllib.error import HTTPError

UA = {"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"}
CACHE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "crawl", "rev_cache")
os.makedirs(CACHE, exist_ok=True)


def get(url):
    f = os.path.join(CACHE, hashlib.sha1(url.encode()).hexdigest() + ".html")
    if os.path.exists(f):
        return open(f, encoding="utf-8").read()
    for attempt in range(3):
        try:
            with urlopen(Request(url, headers=UA), timeout=60) as r:
                t = r.read().decode("utf-8", "replace")
            open(f, "w", encoding="utf-8").write(t)
            time.sleep(0.4)
            return t
        except HTTPError as e:
            if e.code == 404:
                return ""
            time.sleep(3)
        except Exception:
            time.sleep(3 + attempt * 4)
    return ""


def head(url):
    try:
        req = Request(url, headers=UA, method="HEAD")
        with urlopen(req, timeout=40) as r:
            return r.status, int(r.headers.get("Content-Length") or r.headers.get("x-bc-content-length") or 0), r.headers.get("Content-Type", "")
    except HTTPError as e:
        return e.code, 0, ""
    except Exception:
        return 0, 0, ""


idx = get("https://www.revrobotics.com/xmlsitemap.php")
maps = [html.unescape(m) for m in re.findall(r"<loc>([^<]*type=products[^<]*)</loc>", idx)]
urls = set()
for m in maps:
    for loc in re.findall(r"<loc>([^<]+)</loc>", get(m)):
        if re.search(r"/rev-\d\d-\d{4}", loc, re.I) and not re.search(r"-rfb/?$", loc, re.I):
            urls.add(html.unescape(loc).split("?")[0])
print(f"{len(urls)} product urls", file=sys.stderr)

out = []
for i, u in enumerate(sorted(urls), 1):
    p = get(u)
    sku = re.search(r"rev-\d\d-\d{4}", u, re.I).group(0).upper()
    t = re.search(r"<title>([^<]*)", p)
    name = html.unescape(t.group(1)).replace(" - REV Robotics", "").strip() if t else sku
    linked = sorted(set(re.findall(r'https?://(?:www\.)?revrobotics\.com/content/cad/[^"\'\s<>]+', p)))
    cad = None
    cad_files = [c for c in linked if re.search(r"\.(step|stp|zip)$", c, re.I)]
    # 1) a linked file named after this part number (REV-11-1850.STEP, REV-21-1650-V1.1.STEP)
    own = [c for c in cad_files if sku.lower() in c.lower().rsplit("/", 1)[-1]]
    if own:
        cad = sorted(own, key=len)[0]
    # 2) the predictable URL, even when the page links other files (e.g. a tool for the part)
    if not cad:
        for ext in (".STEP", ".zip", ".step", ".ZIP"):
            st, size, ctype = head(f"https://www.revrobotics.com/content/cad/{sku}{ext}")
            time.sleep(0.2)
            if st == 200 and size > 1000 and "html" not in ctype:
                cad = f"https://www.revrobotics.com/content/cad/{sku}{ext}"
                break
    # 3) last resort: the only CAD file the page links
    if not cad and len(cad_files) == 1:
        cad = cad_files[0]
    low = p.lower()
    program = "FTC" if ("/duo/" in low or "ftc" in name.lower() or "rev-41-" in sku.lower() or "rev-45-" in sku.lower()) else "FRC"
    out.append({"sku": sku, "name": name, "url": u, "cad": cad, "program_guess": program})
    if i % 25 == 0:
        print(f"{i}/{len(urls)} cad so far: {sum(1 for o in out if o['cad'])}", file=sys.stderr)
        json.dump(out, open(sys.argv[1], "w", encoding="utf-8"), indent=1)
json.dump(out, open(sys.argv[1], "w", encoding="utf-8"), indent=1)
print(f"done: {len(out)} products, {sum(1 for o in out if o['cad'])} with CAD", file=sys.stderr)
