"""Minimal Onshape REST API client used by the export pipeline.

Auth uses Onshape API keys (Dev Portal -> API keys) sent as HTTP Basic auth.
Every request is counted so you can keep an eye on your plan's API quota.
"""

from __future__ import annotations

import base64
import io
import re
import time
import zipfile
from dataclasses import dataclass

import requests

API_VERSION = "v6"

URL_RE = re.compile(
    r"https?://(?P<host>[^/]+)/documents/(?P<did>[0-9a-f]{24})/"
    r"(?P<wvm>[wvm])/(?P<wvmid>[0-9a-f]{24})/e/(?P<eid>[0-9a-f]{24})"
)


@dataclass(frozen=True)
class ElementRef:
    host: str
    did: str
    wvm: str  # "w" workspace, "v" version, "m" microversion
    wvmid: str
    eid: str

    @classmethod
    def from_url(cls, url: str) -> "ElementRef":
        m = URL_RE.search(url)
        if not m:
            raise ValueError(
                f"Not an Onshape element URL: {url}\n"
                "Expected https://cad.onshape.com/documents/<did>/<w|v|m>/<id>/e/<eid>"
            )
        return cls(**m.groupdict())

    @property
    def path(self) -> str:
        return f"d/{self.did}/{self.wvm}/{self.wvmid}/e/{self.eid}"

    @property
    def is_immutable(self) -> bool:
        return self.wvm in ("v", "m")


class OnshapeError(RuntimeError):
    pass


class OnshapeClient:
    def __init__(self, access_key: str, secret_key: str, base_url: str = "https://cad.onshape.com",
                 max_calls: int | None = None):
        self.base_url = base_url.rstrip("/")
        self.session = requests.Session()
        self.session.auth = (access_key, secret_key)
        self.session.headers.update({
            "Accept": "application/json;charset=UTF-8; qs=0.09",
            "User-Agent": "frc-insert-export/0.1",
        })
        self.calls = 0
        self.max_calls = max_calls

    # ------------------------------------------------------------------ core
    def _request(self, method: str, path: str, *, raw: bool = False, **kwargs):
        if self.max_calls is not None and self.calls >= self.max_calls:
            raise OnshapeError(f"Stopped: reached --max-calls limit ({self.max_calls}).")

        url = path if path.startswith("http") else f"{self.base_url}/api/{API_VERSION}/{path.lstrip('/')}"
        for attempt in range(5):
            self.calls += 1
            resp = self.session.request(method, url, timeout=120, **kwargs)
            if resp.status_code == 429:
                wait = float(resp.headers.get("Retry-After", 2 ** attempt * 5))
                print(f"    rate limited, waiting {wait:.0f}s")
                time.sleep(wait)
                continue
            if resp.status_code >= 500 and attempt < 4:
                time.sleep(2 ** attempt)
                continue
            break

        if resp.status_code == 401:
            raise OnshapeError("401 Unauthorized: check ONSHAPE_ACCESS_KEY / ONSHAPE_SECRET_KEY.")
        if resp.status_code == 403:
            raise OnshapeError(f"403 Forbidden for {url}: your keys can't access this document.")
        if not resp.ok:
            raise OnshapeError(f"{method} {url} -> {resp.status_code}: {resp.text[:500]}")
        return resp.content if raw else resp.json()

    # ------------------------------------------------------------- metadata
    def element_type(self, ref: ElementRef) -> str:
        """Returns 'PARTSTUDIO', 'ASSEMBLY', etc."""
        elements = self._request(
            "GET", f"documents/d/{ref.did}/{ref.wvm}/{ref.wvmid}/elements",
            params={"elementId": ref.eid},
        )
        if not elements:
            raise OnshapeError(f"Element {ref.eid} not found in document {ref.did}.")
        return elements[0]["elementType"]

    def configuration(self, ref: ElementRef) -> list[dict]:
        """Returns the element's configuration parameters (may be empty)."""
        data = self._request("GET", f"elements/{ref.path}/configuration")
        return data.get("configurationParameters", [])

    # --------------------------------------------------------------- export
    def start_translation(self, ref: ElementRef, element_type: str, fmt: str,
                          configuration: str, part_ids: str | None = None) -> str:
        kind = "assemblies" if element_type == "ASSEMBLY" else "partstudios"
        body = {
            "formatName": fmt,
            "storeInDocument": False,
            "configuration": configuration,
        }
        if part_ids:
            body["partIds"] = part_ids
        if element_type == "ASSEMBLY":
            body["flattenAssemblies"] = False
        data = self._request("POST", f"{kind}/{ref.path}/translations", json=body)
        return data["id"]

    def wait_translation(self, translation_id: str, timeout: float = 600) -> list[str]:
        """Poll with backoff (keeps API call count low). Returns external data ids."""
        delay, waited = 2.0, 0.0
        while waited < timeout:
            time.sleep(delay)
            waited += delay
            data = self._request("GET", f"translations/{translation_id}")
            state = data.get("requestState")
            if state == "DONE":
                return data.get("resultExternalDataIds") or []
            if state == "FAILED":
                raise OnshapeError(f"Translation failed: {data.get('failureReason')}")
            delay = min(delay * 1.5, 15.0)
        raise OnshapeError(f"Translation {translation_id} timed out after {timeout:.0f}s.")

    def download_external(self, did: str, file_id: str) -> bytes:
        return self._request(
            "GET", f"documents/d/{did}/externaldata/{file_id}", raw=True,
            headers={"Accept": "application/octet-stream"},
        )

    def shaded_view_png(self, ref: ElementRef, element_type: str, configuration: str,
                        size: int = 300) -> bytes | None:
        kind = "assemblies" if element_type == "ASSEMBLY" else "partstudios"
        data = self._request("GET", f"{kind}/{ref.path}/shadedviews", params={
            "viewMatrix": "isometric",
            "outputWidth": size,
            "outputHeight": size,
            "pixelSize": 0,
            "configuration": configuration,
        })
        images = data.get("images") or []
        return base64.b64decode(images[0]) if images else None


    # ------------------------------------------------------- mate connectors
    def mate_connectors(self, ref: ElementRef, configuration: str, part_ids: str | None = None) -> list[dict]:
        """Evaluates the Part Studio's mate connectors for one configuration.

        Returns [{"name", "origin": [x,y,z] metres, "x": [..], "z": [..]}] in Part Studio coordinates,
        which is also the coordinate frame of the exported Parasolid.
        """
        body = {"script": connector_script(part_ids), "queries": []}
        data = self._request("POST", f"partstudios/{ref.path}/featurescript",
                             params={"configuration": configuration} if configuration else None, json=body)
        for notice in data.get("notices") or []:
            if (notice.get("level") or "").upper() == "ERROR":
                raise OnshapeError(f"FeatureScript error: {notice.get('message')}")
        return normalise_connectors(fs_value(data.get("result")))


# FeatureScript run by Onshape's "evaluate FeatureScript" endpoint. Mate connectors are their own bodies;
# BodyType.MATE_CONNECTOR filtering is unreliable, so every body is tried with evMateConnector instead.
# Values are divided by `meter` so the result is plain numbers.
_CONNECTOR_SCRIPT = """
function(context is Context, queries) {
    var out = [];
    var i = 0;
    for (var q in evaluateQuery(context, %(bodies)s))
    {
        var cs = try silent(evMateConnector(context, { "mateConnector" : q }));
        if (cs == undefined)
            continue;
        i += 1;
        var name = try silent(getProperty(context, { "entity" : q, "propertyType" : PropertyType.NAME }));
        if (name == undefined || name == "")
            name = "Connector " ~ i;
        out = append(out, {
            "name" : name,
            "origin" : [cs.origin[0] / meter, cs.origin[1] / meter, cs.origin[2] / meter],
            "x" : [cs.xAxis[0], cs.xAxis[1], cs.xAxis[2]],
            "z" : [cs.zAxis[0], cs.zAxis[1], cs.zAxis[2]]
        });
    }
    return out;
}
"""


def connector_script(part_ids: str | None = None) -> str:
    if part_ids:
        ids = ", ".join(f'qTransient("{p.strip()}")' for p in part_ids.split(",") if p.strip())
        bodies = f"qMateConnectorsOfParts(qUnion([{ids}]))"
    else:
        bodies = "qEverything(EntityType.BODY)"
    return _CONNECTOR_SCRIPT % {"bodies": bodies}


def fs_value(v):
    """Converts Onshape's typed FeatureScript JSON (BTFSValueArray/Map/...) into plain Python values."""
    if isinstance(v, list):
        return [fs_value(x) for x in v]
    if not isinstance(v, dict):
        return v
    bt = v.get("btType") or v.get("typeName") or ""
    inner = v.get("value", v.get("message"))
    if "Array" in bt:
        return [fs_value(x) for x in inner or []]
    if "Map" in bt:
        out = {}
        for entry in inner or []:
            out[str(fs_value(entry.get("key")))] = fs_value(entry.get("value"))
        return out
    if "Undefined" in bt:
        return None
    if isinstance(inner, (dict, list)):
        return fs_value(inner)
    return inner


def normalise_connectors(raw) -> list[dict]:
    """Validates the script result and makes connector names unique."""
    out, seen = [], {}
    for c in raw or []:
        try:
            item = {
                "name": str(c["name"]),
                "origin": [round(float(n), 9) for n in c["origin"]],
                "x": [round(float(n), 9) for n in c["x"]],
                "z": [round(float(n), 9) for n in c["z"]],
            }
        except (KeyError, TypeError, ValueError):
            continue
        if any(len(item[k]) != 3 for k in ("origin", "x", "z")):
            continue
        base = item["name"]
        seen[base] = seen.get(base, 0) + 1
        if seen[base] > 1:
            item["name"] = f"{base} {seen[base]}"
        out.append(item)
    return out


def is_zip(blob: bytes) -> bool:
    return blob[:4] == b"PK\x03\x04"


def unzip(blob: bytes) -> dict[str, bytes]:
    with zipfile.ZipFile(io.BytesIO(blob)) as zf:
        return {n: zf.read(n) for n in zf.namelist() if not n.endswith("/")}
