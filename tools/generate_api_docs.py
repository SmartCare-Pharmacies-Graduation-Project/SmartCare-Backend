#!/usr/bin/env python3
"""
Builds docs/API_REFERENCE.md from the controllers, so the reference cannot drift from the code.

    python3 tools/generate_api_docs.py

It reads SmartCare.Application/Helpers/ApplicationRouting.cs (route constants) and every controller in
SmartCare.API/Controllers (verbs, roles, XML summaries). Routes it cannot resolve are listed at the end.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ROUTING = ROOT / "SmartCare.Application/Helpers/ApplicationRouting.cs"
CONTROLLERS = ROOT / "SmartCare.API/Controllers"
OUT = ROOT / "docs/API_REFERENCE.md"


def read(path):
    return path.read_text(encoding="utf-8-sig")


def parse_routing(text):
    """Returns {'Rule': 'api/', 'Product.PeopleAlsoBought': 'api/products/...'} for every const string."""
    consts, raw, stack = {}, [], []
    depth_stack = []
    depth = 0
    for line in text.splitlines():
        cls = re.search(r"\b(?:static\s+)?class (\w+)", line)
        if cls:
            stack.append(cls.group(1))
            depth_stack.append(depth)
        m = re.search(r"const string (\w+)\s*=\s*(.+?);", line)
        if m:
            raw.append((".".join(stack), m.group(1), m.group(2)))
        depth += line.count("{") - line.count("}")
        while depth_stack and depth <= depth_stack[-1] and not cls and "}" in line:
            stack.pop()
            depth_stack.pop()

    def resolve(scope, expr, guard=0):
        if guard > 20:
            return None
        parts = [p.strip() for p in re.split(r"\+(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)", expr)]
        out = ""
        for part in parts:
            if part.startswith('"') and part.endswith('"'):
                out += part[1:-1]
                continue
            found = None
            names = part.split(".")
            # search from the innermost scope outwards
            scopes = scope.split(".") if scope else []
            for i in range(len(scopes), -1, -1):
                key = ".".join(scopes[:i] + names)
                if key in consts:
                    found = consts[key]
                    break
                for s, n, e in raw:
                    if f"{s}.{n}" == key or (not s and n == key):
                        found = resolve(s, e, guard + 1)
                        break
                if found is not None:
                    break
            if found is None:
                return None
            out += found
        return out

    for s, n, e in raw:
        value = resolve(s, e)
        if value is not None:
            consts[f"{s}.{n}" if s else n] = value
    # strip the outer class name (ApplicationRouting.)
    return {k.split(".", 1)[1] if k.startswith("ApplicationRouting.") else k: v for k, v in consts.items()}


def summary_of(lines, index):
    """XML doc summary immediately above line `index`."""
    buf, i = [], index - 1
    while i >= 0 and lines[i].strip().startswith(("[", "///")):
        if lines[i].strip().startswith("///"):
            buf.append(re.sub(r"</?[^>]+>", " ", lines[i].strip()[3:]).strip())
        i -= 1
    return " ".join(x for x in reversed(buf) if x).strip()


def auth_of(attrs, class_auth):
    joined = " ".join(attrs)
    if "AllowAnonymous" in joined:
        return "public"
    m = re.search(r'Authorize\(Roles\s*=\s*"([^"]+)"', joined)
    if m:
        return m.group(1).replace(",", ", ")
    if "Authorize" in joined:
        return "signed in"
    return class_auth or "open (no [Authorize])"


def main():
    consts = parse_routing(read(ROUTING))
    rows, unresolved = {}, []

    for path in sorted(CONTROLLERS.glob("*.cs")):
        text = read(path)
        lines = text.splitlines()
        aliases = {m.group(1): m.group(2) for m in re.finditer(r"using (\w+)\s*=\s*[\w.]*ApplicationRouting\.(\w+);", text)}
        matches = list(re.finditer(r"class (\w+)\s*:\s*(\w+)", text))
        for n, cm in enumerate(matches):
            region_end = matches[n + 1].start() if n + 1 < len(matches) else len(text)
            end_line = text[:region_end].count("\n")
            cname = cm.group(1)
            if cname.endswith("Request") or cname.startswith("Mediator"):
                continue
            head = text[max(0, cm.start() - 400):cm.start()]
            class_attrs = re.findall(r"\[(?:Authorize|Route)[^\]]*\]", head.split("}")[-1])
            class_auth = auth_of(class_attrs, "")
            prefix = ""
            rm = re.search(r'\[Route\("([^"]*)"\)\]', " ".join(class_attrs))
            if rm:
                prefix = rm.group(1).replace("[controller]", cname.replace("Controller", "").lower())

            body_start = cm.end()
            idx_lines = text[:body_start].count("\n")
            i = idx_lines
            while i < min(len(lines), end_line + 1):
                line = lines[i]
                verbs = re.findall(r"\bHttp(Get|Post|Put|Delete|Patch)\(([^)]*)\)", line)
                if not verbs:
                    i += 1
                    continue
                # attributes may be on the lines above or on the same line
                j = i
                attrs = [line]
                while j > 0 and lines[j - 1].strip().startswith("["):
                    j -= 1
                    attrs.append(lines[j])
                # method name and parameters
                k = i
                while k < len(lines) and "(" not in re.sub(r"\[[^\]]*\]", "", lines[k]).replace("Http", ""):
                    k += 1
                sig = " ".join(l.strip() for l in lines[k:k + 3])
                sig = re.sub(r"\[Http[^\]]*\]|\[Authorize[^\]]*\]|\[AllowAnonymous\]|\[RequestSizeLimit[^\]]*\]|\[ProducesResponseType[^\]]*\]", "", sig)
                nm = re.search(r"(?:Task<IActionResult>|IActionResult)\s+(\w+)\s*\(([^)]*)\)", sig)
                params = nm.group(2).strip() if nm else ""
                params = re.sub(r"\[FromRoute\]|\[FromQuery\]|\[FromBody\]|CancellationToken ct,?\s*", "", params).strip(", ")
                summary = summary_of(lines, j)
                auth = auth_of(attrs, class_auth)
                for verb, arg in verbs:
                    arg = arg.strip()
                    route = None
                    pieces = [x.strip() for x in re.split(r"\+(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)", arg)]
                    resolved = []
                    for piece in pieces:
                        if piece.startswith('"'):
                            resolved.append(piece.strip('"'))
                            continue
                        name = piece
                        if name.split(".")[0] in aliases:
                            name = aliases[name.split(".")[0]] + "." + name.split(".", 1)[1]
                        elif name.startswith("ApplicationRouting."):
                            name = name.split(".", 1)[1]
                        resolved.append(consts.get(name))
                    if all(r is not None for r in resolved):
                        route = "".join(resolved)
                    if route is None:
                        unresolved.append(f"{path.name}: {verb.upper()} {arg}")
                        continue
                    if prefix and not route.startswith(("api/", "/")):
                        route = f"{prefix}/{route}"
                    rows.setdefault(cname.replace("Controller", ""), []).append(
                        (verb.upper(), "/" + route.lstrip("/"), auth, summary, params))
                i += 1

    out = ["# API reference", "",
           "_Generated by `tools/generate_api_docs.py` from the controllers. Do not edit by hand; run the script again._", "",
           "Every response uses the same envelope: `{ \"succeeded\": bool, \"statusCode\": int, \"message\": string, \"data\": ..., \"errors\": ... }`.",
           "Authentication is a JWT bearer token: `Authorization: Bearer <token>`. Roles are listed per endpoint.", ""]
    total = 0
    for group in sorted(rows):
        out += [f"## {group}", "", "| Method | Route | Access | Description | Input |", "|---|---|---|---|---|"]
        for verb, route, auth, summary, params in sorted(rows[group], key=lambda r: (r[1], r[0])):
            total += 1
            cell = lambda s: s.replace("|", "\\|").replace("\n", " ")
            out.append(f"| {verb} | `{route}` | {cell(auth)} | {cell(summary)} | {('`' + cell(params) + '`') if params else ''} |")
        out.append("")
    out.insert(5, f"**{total} endpoints** in {len(rows)} groups.\n")
    if unresolved:
        out += ["## Routes the generator could not resolve", ""] + [f"- {u}" for u in unresolved] + [""]
    OUT.write_text("\n".join(out), encoding="utf-8")
    print(f"{total} endpoints, {len(rows)} groups, {len(unresolved)} unresolved -> {OUT.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.exit(main())
