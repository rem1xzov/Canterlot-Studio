"""Local budgets. No provider calls for context reduction."""

import asyncio, json, re, time
import httpx

MAX_ATTACHMENTS = 12_288
MAX_CONTEXT = 48000
MAX_OUTPUT = 12000
MAX_SSE = 2000000
REQUEST_SECONDS = 90


def clip(text, limit):
    raw = text.encode()
    if len(raw) <= limit:
        return text
    mark = f"\n[… {len(raw)} bytes total · truncated …]\n"
    if limit <= len(mark.encode()) + 1:
        return raw[: max(0, limit)].decode(errors="ignore")
    size = (limit - len(mark.encode())) // 2
    return (
        raw[:size].decode(errors="ignore") + mark + raw[-size:].decode(errors="ignore")
    )


def scrub(text, key=""):
    if key:
        text = text.replace(key, "[redacted]")
    text = re.sub(
        r"(?is)-----BEGIN [^-]*PRIVATE KEY-----.*?(?:-----END [^-]*PRIVATE KEY-----|\Z)",
        "[redacted]",
        text,
    )
    text = re.sub(
        r'(?im)^.*\b(?:api[_-]?key|password|passwd|secret|authorization|access[_-]?token|token)["\x27]?\s*[:=].*$',
        "[redacted]",
        text,
    )
    return re.sub(
        r"(?i)\b(?:Bearer\s+|sk-|gh[pousr]_|github_pat_|AKIA)[a-z0-9_./+=-]{12,}",
        "[redacted]",
        text,
    )


class ContextLimit(ValueError):
    pass


def size(value):
    return len(json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode())


def compact(messages, limit=MAX_CONTEXT):
    """Drop whole assistant/tool groups only. Preserve system and active user."""
    head = []
    groups = []
    for m in messages:
        if m["role"] == "system":
            head.append(m)
            continue
        if m["role"] == "tool":
            groups[-1].append(m)
        else:
            groups.append([m])
    active = max(i for i, g in enumerate(groups) if g[0]["role"] == "user")
    kept = []
    for i, group in reversed(list(enumerate(groups))):
        rows = []
        for msg in group:
            v = msg.get("content")
            if v and i != active:
                v = clip(v, 900 if i < len(groups) - 2 else MAX_OUTPUT)
                msg = dict(msg, content=v)
            rows.append(msg)
        kept.insert(0, rows)

    def flatten():
        return head + [m for g in kept for m in g]

    removed = 0
    while size(flatten()) > limit:
        idx = next(
            (i for i, g in enumerate(kept[:-1]) if g[0] is not groups[active][0]),
            None,
        )
        if idx is None:
            for maximum in (1000, 500, 200):
                for msg in kept[-1]:
                    if msg["role"] == "tool":
                        msg["content"] = clip(msg["content"], maximum)
                if size(flatten()) <= limit:
                    break
            else:
                raise ContextLimit("Active context too large")
            break
        kept.pop(idx)
        removed += 1
    while kept and kept[0][0]["role"] != "user":
        kept.pop(0)
        removed += 1
    return flatten(), removed


def request_timeout(url, payload):
    # Local CPU inference may spend most of the deadline on prompt evaluation.
    # receive() continues polling Stop and the overall deadline during that wait.
    local_model = payload is not None and httpx.URL(url).host in (
        "127.0.0.1", "::1", "localhost"
    )
    return httpx.Timeout(25, read=REQUEST_SECONDS if local_model else 25)


async def _chunks(url, headers, payload, params):
    async with httpx.AsyncClient(
        timeout=request_timeout(url, payload), trust_env=False, follow_redirects=False
    ) as client:
        async with client.stream(
            "POST" if payload is not None else "GET",
            url,
            headers={**headers, "Accept-Encoding": "identity"},
            json=payload,
            params=params,
        ) as r:
            r.raise_for_status()
            if r.headers.get("content-encoding", "identity") != "identity":
                raise ValueError("Unsupported content encoding")
            async for chunk in r.aiter_raw():
                yield chunk


def receive(url, stop, headers=None, payload=None, params=None):
    """Interrupt pending connects and idle reads without leaving a reader thread."""
    limit = MAX_SSE if payload is not None else 500000
    deadline = time.monotonic() + (REQUEST_SECONDS if payload is not None else 12)
    stream = _chunks(url, headers or {}, payload, params)

    async def next_chunk():
        task = asyncio.create_task(anext(stream))
        try:
            while True:
                if stop.is_set():
                    raise InterruptedError()
                if time.monotonic() >= deadline:
                    raise TimeoutError()
                if (await asyncio.wait([task], timeout=0.075))[0]:
                    return task.result()
        finally:
            if not task.done():
                task.cancel()
                await asyncio.gather(task, return_exceptions=True)

    with asyncio.Runner() as loop:
        try:
            while True:
                try:
                    data = loop.run(next_chunk())
                except StopAsyncIteration:
                    return
                limit -= len(data)
                if limit < 0:
                    raise ValueError("Response too large")
                yield data
        finally:
            loop.run(stream.aclose())


def lines(chunks):
    pending = bytearray()
    first = True
    for chunk in chunks:
        pending.extend(chunk)
        while (end := pending.find(b"\n")) >= 0:
            if end > 256000:
                raise ValueError("Event too large")
            yield pending[:end].decode("utf-8-sig" if first else "utf8").rstrip("\r")
            first = False
            del pending[: end + 1]
        if len(pending) > 256000:
            raise ValueError("Event too large")
    if pending:
        yield pending.decode()
