# /// script
# requires-python = ">=3.12"
# dependencies = ["zensical==0.1.8"]
# ///
"""The documentation site (zensical.toml): preview it, or build it and check its links.

    uv run scripts/docs.py serve   # preview at http://localhost:8000, reloads when a page changes
    uv run scripts/docs.py build   # strict build into site/, then a link check

uv is all it needs: it brings Python and Zensical in the versions of scripts/docs.py.lock.

`build` is strict: Zensical stops on any warning (a missing page or snippet, a broken heading link), and
then every link in the built HTML must reach a file of the site. Links to files of the repository that are
not pages (the design docs, the code) lead to GitHub; see scripts/docsite/testmap_docsite.py.

To move to another version of Zensical, change it above and run `uv lock --script scripts/docs.py`.
"""

from __future__ import annotations

import os
import subprocess
import sys
from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parent.parent
SITE = ROOT / "site"


def zensical(*args: str) -> int:
    env = dict(os.environ)
    extension = str(ROOT / "scripts" / "docsite")
    env["PYTHONPATH"] = os.pathsep.join(p for p in (extension, env.get("PYTHONPATH")) if p)
    return subprocess.run([sys.executable, "-m", "zensical", *args], cwd=ROOT, env=env).returncode


class _Links(HTMLParser):
    def __init__(self) -> None:
        super().__init__()
        self.links: list[str] = []
        self.ids: set[str] = set()

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        values = dict(attrs)
        if values.get("id"):
            self.ids.add(values["id"] or "")
        if tag in ("a", "link") and values.get("href"):
            self.links.append(values["href"] or "")
        elif tag in ("img", "script") and values.get("src"):
            self.links.append(values["src"] or "")


def _parse(page: Path, cache: dict[Path, _Links]) -> _Links:
    if page not in cache:
        parser = _Links()
        parser.feed(page.read_text(encoding="utf-8"))
        cache[page] = parser
    return cache[page]


def check_links(site: Path) -> list[str]:
    """Every link in the built HTML that does not reach a file of the site (or an id in it)."""
    cache: dict[Path, _Links] = {}
    broken = []
    for page in sorted(site.rglob("*.html")):
        if page.parent == site and page.name == "404.html":  # served at any path, so its links are absolute
            continue
        for link in _parse(page, cache).links:
            parts = urlsplit(link)
            if parts.scheme or parts.netloc or link.startswith(("#", "mailto:")):
                continue
            where = page.relative_to(site).as_posix()
            if link.startswith("/"):
                broken.append(f"{where}: {link} (absolute; the site may not be served from /)")
                continue
            target = (page.parent / unquote(parts.path)).resolve()
            if target.is_dir():
                target = target / "index.html"
            if not target.is_file() or not target.is_relative_to(site.resolve()):
                broken.append(f"{where}: {link}")
            elif (parts.fragment and target.suffix == ".html"
                  and parts.fragment not in _parse(target, cache).ids):
                broken.append(f"{where}: {link} (no such anchor)")
    return broken


def main(argv: list[str]) -> int:
    command, rest = (argv[0], argv[1:]) if argv else ("", [])
    if command == "serve":
        return zensical("serve", *rest)
    if command == "build":
        code = zensical("build", "--strict", "--clean", *rest)
        if code:
            return code
        broken = check_links(SITE)
        for line in broken:
            print(f"broken link: {line}", file=sys.stderr)
        if broken:
            print(f"{len(broken)} broken links", file=sys.stderr)
            return 1
        print(f"site: {SITE.relative_to(ROOT)}, links checked")
        return 0
    print(__doc__, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
