"""Opt-in, read-only source tools. No credentials, JS, cookies or redirect traversal."""
import asyncio
import ipaddress
import json
import queue
import re
import socket
import threading
import time
from html.parser import HTMLParser
from urllib.parse import quote, unquote, urlsplit

import httpx

from limits import clip, receive, scrub


WIKIS = {
    lang: f"https://{lang}.wikipedia.org/w/api.php" for lang in ("en", "ru")
}
MAX_DOCUMENT = 256_000
READ_SECONDS = 12
DNS_SLOTS = threading.BoundedSemaphore(2)
USER_AGENT = "CanterlotStudio/0.1 (interactive, user-approved document reader)"
TOO_LARGE = "Document exceeds 256 KB"
DENIED = "Only public HTTPS documents without credentials or query strings are supported"
ERRORS = {
    TOO_LARGE, DENIED, "No public address", "Unsupported document type",
    "Compressed content not supported", "Redirect not followed",
    "Source returned no readable text", "Search provider returned an invalid response",
    "Search query must be 1–400 printable characters", "Web source unavailable",
}


class Text(HTMLParser):
    """Bounded input only; HTML is never rendered and subresources never loaded."""
    skip = {"script", "style", "template", "noscript", "svg", "head", "iframe", "object"}
    blocks = {"p", "div", "li", "tr", "br", "section", "article", "pre",
              "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "dt", "dd"}

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.hidden = []
        self.parts = []

    def handle_starttag(self, tag, attrs):
        if tag in self.skip:
            self.hidden.append(tag)
        elif not self.hidden and tag in self.blocks:
            self.parts.append("\n")

    def handle_endtag(self, tag):
        if self.hidden and tag == self.hidden[-1]:
            self.hidden.pop()
        elif not self.hidden and tag in self.blocks:
            self.parts.append("\n")

    def handle_data(self, data):
        if not self.hidden:
            self.parts.append(data)

    def result(self):
        return "\n".join(s for line in "".join(self.parts).splitlines()
                          if (s := " ".join(line.split())))


def clear_text(raw, limit):
    if not isinstance(raw, str):
        return ""
    parser = Text()
    parser.feed(raw[:16000])
    parser.close()
    return clip(parser.result(), limit)


def validate_query(query):
    if not (isinstance(query, str) and query.strip() and query.isprintable()
            and len(query) <= 400):
        raise ValueError("Search query must be 1–400 printable characters")
    if scrub(query) != query:
        raise ValueError("Sensitive search")
    return query


def public_ip(value):
    addr = ipaddress.ip_address(value)
    if not addr.is_global or addr.is_multicast or addr.is_reserved or addr.is_link_local:
        return False
    if isinstance(addr, ipaddress.IPv6Address):
        # Exclude transition/translation schemes, even if marked globally routable.
        if (addr.ipv4_mapped or addr.sixtofour or addr.teredo
                or addr in ipaddress.ip_network("64:ff9b::/96")
                or addr in ipaddress.ip_network("64:ff9b:1::/48")):
            return False
    return True


def public_url(value):
    if not (isinstance(value, str) and 1 <= len(value) <= 2048 and value.isprintable()):
        raise ValueError(DENIED)
    if any(c.isspace() for c in value) or any(c in value for c in "?\\#"):
        raise ValueError(DENIED)
    decoded = unquote(value)
    if not decoded.isprintable() or scrub(decoded) != decoded:
        raise ValueError(DENIED)
    try:
        split = urlsplit(value)
        url = httpx.URL(value)
        host = url.raw_host.decode("ascii").lower()
        if (split.scheme.lower() != "https" or not host or "@" in split.netloc
                or "%" in split.netloc or split.port not in (443, None)):
            raise ValueError()
        # Canonical named hosts only (no IP literals, localhost aliases or numeric
        # address forms); DNS answers are validated separately before connection.
        if (len(host) > 253 or not re.fullmatch(r"[a-z0-9.-]+", host)
                or "." not in host or not re.search(r"\.[a-z][a-z0-9-]*$", host)
                or any(not re.fullmatch(r"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?", l)
                       for l in host.split("."))
                or host.endswith((".localhost", ".local", ".internal", ".home.arpa",
                                  ".test", ".invalid", ".onion"))):
            raise ValueError()
        return url
    except (ValueError, UnicodeError, httpx.InvalidURL) as exc:
        raise ValueError(DENIED) from exc


def search_source(endpoint, query, stop):
    """Search only an owner-configured endpoint. Caller obtains one-shot consent."""
    query = validate_query(query)
    wiki = next((lang for lang, url in WIKIS.items() if url == endpoint), None)
    if wiki:
        params = dict(action="query", list="search", srsearch=query, srlimit="5",
                      srprop="snippet", format="json", formatversion="2")
    else:
        params = dict(q=query, format="json")
    raw = b"".join(receive(endpoint, stop, headers={"User-Agent": USER_AGENT}, params=params))
    try:
        data = json.loads(raw)
        rows = data["query"]["search"] if wiki else data["results"]
        if not isinstance(rows, list):
            raise ValueError()
        results = []
        for row in rows[:5]:
            if not isinstance(row, dict):
                continue
            title = clear_text(row.get("title"), 240)
            url = row.get("url")
            if wiki and title:
                url = f"https://{wiki}.wikipedia.org/wiki/" + quote(
                    row["title"][:300].replace(" ", "_"), safe="()_-"
                )
            # URL candidates are data only. Do not copy signed queries/unsafe origins.
            try:
                url = str(public_url(url))
            except ValueError:
                url = ""
            snippet = clear_text(row.get("snippet" if wiki else "content"), 700)
            if title or snippet or url:
                results.append(dict(title=title, url=url, excerpt=snippet))
        return json.dumps(dict(trust="untrusted_external_data", provider="Wikipedia/"+wiki
                               if wiki else "SearXNG", results=results), ensure_ascii=False)
    except (ValueError, KeyError, TypeError, RecursionError, UnicodeError) as exc:
        raise ValueError("Search provider returned an invalid response") from exc


def public_address(host, stop, deadline):
    if not DNS_SLOTS.acquire(blocking=False):
        raise ValueError("Web source unavailable")
    answer = queue.Queue(maxsize=1)

    def resolve():
        try:
            records = socket.getaddrinfo(host, 443, type=socket.SOCK_STREAM)
            ips = list(dict.fromkeys(r[4][0] for r in records))
            value = ips[0] if ips and all(public_ip(ip) for ip in ips) else None
        except (OSError, ValueError):
            value = None
        finally:
            DNS_SLOTS.release()
        answer.put_nowait(value)

    # OS DNS may outlive cancellation: limit abandoned calls process-wide and
    # never let the worker perform I/O beyond name resolution.
    try:
        threading.Thread(target=resolve, daemon=True).start()
    except RuntimeError:
        DNS_SLOTS.release()
        raise
    while not stop.is_set():
        left = deadline - time.monotonic()
        if left <= 0:
            raise TimeoutError()
        try:
            address = answer.get(timeout=min(.075, left))
        except queue.Empty:
            continue
        if not address:
            raise ValueError("No public address")
        return address
    raise InterruptedError()


async def _download(url, address):
    host = url.raw_host.decode("ascii")
    # New client per reviewed source: no proxy, cookie jar reuse or auth header.
    # Dial exactly the validated address; Host, SNI and TLS cert verification
    # still refer to the hostname the user reviewed.
    async with httpx.AsyncClient(trust_env=False, follow_redirects=False, timeout=6) as c:
        async with c.stream(
            "GET", url.copy_with(host=address),
            extensions={"sni_hostname": host},
            headers={"Host": host, "User-Agent": USER_AGENT, "Accept-Encoding": "identity",
                     "Accept": "text/html,text/plain,text/markdown,application/xhtml+xml"},
        ) as response:
            if response.is_redirect:
                raise ValueError("Redirect not followed")
            response.raise_for_status()
            if response.headers.get("content-encoding", "identity").lower() != "identity":
                raise ValueError("Compressed content not supported")
            mime = response.headers.get("content-type", "").split(";", 1)[0].strip().lower()
            if mime not in ("text/html", "application/xhtml+xml", "text/plain", "text/markdown"):
                raise ValueError("Unsupported document type")
            advertised = response.headers.get("content-length")
            if advertised and (not advertised.isdecimal() or int(advertised) > MAX_DOCUMENT):
                raise ValueError(TOO_LARGE)
            data = bytearray()
            async for block in response.aiter_raw(chunk_size=8192):
                if len(data) + len(block) > MAX_DOCUMENT:
                    raise ValueError(TOO_LARGE)
                data.extend(block)
            return bytes(data), mime, response.charset_encoding or "utf-8"


async def _bounded(url, address, stop, deadline):
    task = asyncio.create_task(_download(url, address))
    try:
        while not stop.is_set():
            left = deadline - time.monotonic()
            if left <= 0:
                raise TimeoutError()
            if (await asyncio.wait([task], timeout=min(.075, left)))[0]:
                return task.result()
        raise InterruptedError()
    finally:
        if not task.done():
            task.cancel()
            await asyncio.gather(task, return_exceptions=True)


def read_source(source, stop):
    url = public_url(source)
    if stop.is_set():
        raise InterruptedError()
    deadline = time.monotonic() + READ_SECONDS
    address = public_address(url.raw_host.decode("ascii"), stop, deadline)
    if stop.is_set():
        raise InterruptedError()
    data, mime, charset = asyncio.run(_bounded(url, address, stop, deadline))
    # Restrict server-selected codecs to ordinary text encodings; never interpret
    # compressed/transform codecs. UTF-8 fallback degrades unsupported pages safely.
    if charset.lower() not in ("utf-8", "utf8", "us-ascii", "iso-8859-1", "windows-1251",
                               "windows-1252", "koi8-r"):
        charset = "utf-8"
    text = data.decode(charset, errors="replace")
    if mime in ("text/html", "application/xhtml+xml"):
        page = Text()
        page.feed(text)
        page.close()
        text = page.result()
    text = "".join(c for c in text if c.isprintable() or c in "\n\t")
    if not text.strip():
        raise ValueError("Source returned no readable text")
    return json.dumps(dict(trust="untrusted_external_data", url=str(url), type=mime,
                           text=clip(text.strip(), 8500)), ensure_ascii=False)
