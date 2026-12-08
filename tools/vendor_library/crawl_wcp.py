"""Downloads WCP's CAD tables (one public Google Sheet tab per wcproducts.com product page).

    python crawl_wcp.py crawl/wcp_pages.json crawl/wcp_csv

wcp_pages.json maps each product page to its sheet tab ({"htd-timing-pulleys": 931764922, ...}). wcproducts.com
refuses scripted requests, so get it from a browser: open any wcproducts.com product page, open the developer
console and run

    copy(JSON.stringify({vendor: "wcpgids", items: JSON.parse([...document.scripts].map(s => s.textContent)
         .find(t => t.includes("var GIDS")).match(/var GIDS = (\\{[^}]*\\})/)[1])}))

then paste into crawl/wcp_pages.json. Each CSV row is P/N, Description, Material, CAD (STEP URL), Onshape, ...
"""
import json
import os
import sys
import time
from urllib.request import Request, urlopen

SHEET = "1tehCmOW95wxx2V0X33oasOaFoO0024LO5azaQxQdc6E"   # "WCP - Site CAD Tables", read by wcproducts.com itself


def main():
    pages = json.load(open(sys.argv[1], encoding="utf-8"))
    pages = pages.get("items", pages)
    out = sys.argv[2]
    os.makedirs(out, exist_ok=True)
    for slug, gid in pages.items():
        f = os.path.join(out, slug + ".csv")
        if os.path.exists(f):
            continue
        url = f"https://docs.google.com/spreadsheets/d/{SHEET}/gviz/tq?tqx=out:csv&gid={gid}"
        try:
            data = urlopen(Request(url, headers={"User-Agent": "Mozilla/5.0"}), timeout=30).read()
            open(f, "wb").write(data)
        except Exception as e:
            print(f"{slug}: {e}", file=sys.stderr)
        time.sleep(0.3)
    print(f"{len(os.listdir(out))} WCP tables in {out}")


if __name__ == "__main__":
    main()
