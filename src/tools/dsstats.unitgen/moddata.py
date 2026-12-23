"""Read the replay-selected SC2 data archives without extracting them to disk."""
import re
from hashlib import sha256
from xml.etree import ElementTree as ET


def archives(mod, replay, cache, dependencies):
    import mpyq

    paths = list(dependencies)
    if replay:
        details = mpyq.MPQArchive(str(replay), listfile=False).read_file("replay.details")
        handles = re.findall(rb"s2ma.{36}", details, re.S)
        if not handles:
            raise ValueError("No s2ma handles in replay.details")
        for handle in handles:
            digest = handle[8:].hex()
            paths.append(cache / digest[:2] / digest[2:4] / (digest + ".s2ma"))
    else:
        paths.append(mod)

    for path in dict.fromkeys(paths):
        if not path.is_file():
            yield path.name, None, "missing dependency"
            continue
        with path.open("rb") as stream:
            header = stream.read(80)
        if header.startswith(b"Standard Data:"):
            yield path.name, None, header.decode(errors="replace") + " (external)"
            continue
        digest = sha256(path.read_bytes()).hexdigest()
        if re.fullmatch("[0-9a-f]{64}", path.stem) and path.stem != digest:
            raise ValueError(f"Cache hash mismatch for {path.name}")
        yield digest, mpyq.MPQArchive(str(path), listfile=False), "archive"


class ModData:
    def __init__(self):
        self.units = {}
        self.parents = {}
        self.prices = {}
        self.strings = {}
        self.sources = {}
        self.issues = set()

    def load(self, sources):
        for digest, archive, status in sources:
            self.sources[digest] = status
            if archive is None:
                continue
            for kind in ("Unit", "Abil"):
                xml = archive.read_file(f"Base.SC2Data\\GameData\\{kind}Data.xml")
                if xml:
                    self.merge(ET.fromstring(xml))
            strings = archive.read_file(r"enUS.SC2Data\LocalizedData\GameStrings.txt")
            if strings:
                for line in strings.decode("utf-8-sig").splitlines():
                    key, sep, value = line.partition("=")
                    if sep:
                        self.strings[key] = value
        if not self.units:
            raise ValueError("No UnitData.xml found in supplied archives")

    def merge(self, root):
        for node in root:
            name = node.get("id")
            if not name:
                continue
            if node.tag == "CUnit":
                if node.get("parent"):
                    self.parents[name] = node.get("parent")
                values = self.units.setdefault(name, {})
                for field in node:
                    if field.tag in ("Name", "LifeMax", "ShieldsMax", "Attributes", "PlaneArray", "CostResource"):
                        values[field.tag, field.get("index")] = field.get("value")
            elif node.get("Unit") and node.get("Placement"):
                price = node.find("./Cost/Resource[@index='Minerals']")
                if price is not None:
                    self.prices[node.get("Unit"), name] = price.get("value")

    def inspect(self, raw):
        if raw not in self.units:
            return {}
        stack = []
        name = raw
        while name:
            if name in stack or name not in self.units:
                self.issues.add(f"{raw} unresolved parent {name}")
                break
            stack.append(name)
            name = self.parents.get(name)
        fields = {}
        for name in reversed(stack):
            fields.update(self.units[name])
        key = fields.get(("Name", None)) or "Unit/Name/" + raw
        return {
            "label": self.strings.get(key), "stringKey": key,
            "life": fields.get(("LifeMax", None)), "shields": fields.get(("ShieldsMax", None)),
            "cost": fields.get(("CostResource", "Minerals")),
            "placement": {a: p for (u, a), p in self.prices.items() if u == raw},
            "parents": stack[1:],
            **{tag: sorted(i for (t, i), v in fields.items() if t == tag and v == "1" and i)
               for tag in ("Attributes", "PlaneArray")}
        }
