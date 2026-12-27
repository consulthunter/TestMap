"""Markdown extension for the documentation site (zensical.toml): the Markdown keeps the links that
work on GitHub, and this makes them work on the site.

The site is built from Docs/ (`docs_dir`) without the files `exclude_docs` leaves out (the design
docs). Files from the repository root are pages through a stub in Docs/ that includes
them (`--8<-- "README.md"`); `pages` maps each such file to its stub. A relative link is resolved
from the file it was written in, the included file for a stub, and then points at:

- the site page of that file: a stub's page for a root file, the page itself for a file in Docs/;
- otherwise, when the file exists in the repository: the file on GitHub
  (`<repo_url>/blob/<branch>/<path>`, `tree` for a folder).

A link to a file that does not exist is left as written, so the link check in scripts/docs.py
reports it.
"""

from __future__ import annotations

import posixpath
from pathlib import Path
from typing import Any
from urllib.parse import urlsplit

import pathspec
from markdown import Extension, Markdown
from markdown.treeprocessors import Treeprocessor
from zensical.extensions.context import ContextPreprocessor


class SiteLinks(Treeprocessor):
    def __init__(self, md: Markdown, branch: str, pages: dict[str, str]) -> None:
        super().__init__(md)
        self.branch = branch
        self.pages = pages
        """Repository file -> its stub page in docs_dir."""

    def run(self, root: Any) -> None:
        context = ContextPreprocessor.from_markdown(self.md)
        if context is None:
            return
        config = context.config
        repo_url = (config.get("repo_url") or "").rstrip("/")
        top = Path(config.get("config_file_path") or "zensical.toml").resolve().parent
        docs = Path(config.get("docs_dir") or "docs")
        docs = (docs if docs.is_absolute() else top / docs).resolve()
        prefix = docs.relative_to(top).as_posix().rstrip("/") + "/"
        excluded = pathspec.GitIgnoreSpec.from_lines((config.get("exclude_docs") or "").splitlines())
        stubs = {page: source for source, page in self.pages.items()}
        page = context.page.path.replace("\\", "/")
        source = stubs.get(page, prefix + page)  # the file the links were written in
        for a in root.iter("a"):
            href = a.get("href") or ""
            parts = urlsplit(href)
            if parts.scheme or parts.netloc or not parts.path or href.startswith(("#", "/")):
                continue
            target = posixpath.normpath(posixpath.join(posixpath.dirname(source), parts.path))
            path = top / target
            if target.startswith("../") or not path.exists():
                continue
            fragment = f"#{parts.fragment}" if parts.fragment else ""
            site_page = self.pages.get(target)
            if site_page is None and target.startswith(prefix):
                inside = target[len(prefix):]
                if not excluded.match_file(inside + "/" if path.is_dir() else inside):
                    site_page = inside
            if site_page is not None:
                a.set("href", posixpath.relpath(site_page, posixpath.dirname(page) or ".") + fragment)
            elif repo_url:
                kind = "tree" if path.is_dir() else "blob"
                a.set("href", f"{repo_url}/{kind}/{self.branch}/{target}{fragment}")


class SiteLinksExtension(Extension):
    def __init__(self, **kwargs: Any) -> None:
        self.config = {
            "branch": ["main", "The branch GitHub links point at."],
            "pages": [{}, "Repository file -> the stub page in docs_dir that includes it."],
        }
        super().__init__(**kwargs)

    def extendMarkdown(self, md: Markdown) -> None:
        # After inline links are built (priority 20), before the table of contents.
        links = SiteLinks(md, self.getConfig("branch"), dict(self.getConfig("pages")))
        md.treeprocessors.register(links, "testmap_site_links", 19)


def makeExtension(**kwargs: Any) -> SiteLinksExtension:
    return SiteLinksExtension(**kwargs)
