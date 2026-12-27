"""Presentation and local preferences. No profile changes tool permissions."""

from PySide6.QtCore import Qt, QPointF, QRectF
from PySide6.QtGui import QPainter, QPixmap, QColor, QPen, QPainterPath, QImageReader

names = [
    "Rainbow Dash",
    "Twilight",
    "Rarity",
    "Fluttershy",
    "Pinkie Pie",
    "Applejack",
    "Sunset Shimmer",
    "Starlight Glimmer",
    "Princess Celestia",
    "Princess Luna",
    "Princess Cadance",
]
roles = [
    "Coding",
    "Architecture",
    "Interface",
    "QA",
    "Ideas",
    "Refactoring",
    "Debugging",
    "Integrations",
    "Coordination",
    "Security",
    "Documentation",
]
prompts = [
    "Build in small, verifiable steps.",
    "Trace dependencies and define module boundaries.",
    "Focus on typography and accessibility.",
    "Explore edge cases and write tests.",
    "Suggest unexpected, practical solutions.",
    "Simplify code without changing behaviour.",
    "Reproduce the failure, then verify the fix.",
    "Check API contracts and error handling.",
    "Assign responsibilities and bring the results together.",
    "Review risks and suggest safeguards.",
    "Explain with reproducible examples.",
]
streaming = [
    ("На связи! Пишу ответ", "On it! Writing back"),
    ("Собираю ответ по пунктам", "Putting the answer in order"),
    ("Оформляю ответ", "Polishing the response"),
    ("Аккуратно формулирую", "Writing with care"),
    ("Делюсь идеей", "Sharing an idea"),
    ("Пишу по существу", "Getting to the point"),
    ("Поясняю детали", "Explaining the details"),
    ("Связываю детали", "Connecting the details"),
    ("Собираю всё вместе", "Bringing it together"),
    ("Пишу замечания", "Sharing observations"),
    ("Подбираю слова", "Finding the words"),
]
# Distinct single-stroke emblems in a shared 48-unit grid.
paths = [
    "M 9 16 L 22 16 L 16 26 L 25 26 L 20 39 L 38 19 L 28 19 L 33 10",
    "M 8 24 L 20 20 L 24 7 L 28 20 L 40 24 L 28 28 L 24 41 L 20 28 Z",
    "M 8 19 L 16 11 L 32 11 L 40 19 L 24 38 Z M 8 19 L 40 19 M 19 19 L 24 38 L 29 19",
    "M 24 26 C 1 -6 6 38 23 25 C 4 45 29 39 24 26 C 44 2 44 32 25 25 C 44 41 21 41 24 26",
    "M 10 34 L 13 21 L 24 32 Z M 18 16 L 16 10 M 24 21 C 25 8 35 8 32 14 C 28 19 26 9 36 8 M 29 26 L 39 23 M 30 33 L 34 36",
    "M 10 37 C 14 15 14 14 39 10 C 36 32 27 38 15 32 M 10 37 L 29 20",
    "M 7 28 L 41 28 M 14 28 C 14 12 34 12 34 28 M 14 35 L 34 35 M 24 7 L 24 11 M 8 14 L 12 17 M 40 14 L 36 17",
    "M 19 15 L 23 11 C 34 1 46 15 35 25 L 31 29 M 29 33 L 25 37 C 14 47 2 33 13 23 L 17 19 M 17 31 L 31 17",
    "M 10 29 L 8 14 L 17 21 L 24 10 L 31 21 L 40 14 L 38 29 Z M 13 35 L 35 35",
    "M 32 9 C 9 3 2 35 24 39 C 30 40 37 36 40 30 C 23 35 18 14 32 9 Z",
    "M 24 38 C 1 24 8 6 20 13 L 24 17 L 28 13 C 40 6 47 24 24 38 Z M 17 24 L 22 24 L 25 21 L 29 26 L 32 26",
]


def emblem(index, color):
    pix = QPixmap(96, 96)
    pix.fill(Qt.transparent)
    with QPainter(pix) as p:
        p.scale(2, 2)
        p.setRenderHint(QPainter.Antialiasing)
        p.setBrush(QColor(color).darker(390))
        p.setPen(QPen(QColor(color).darker(230), 1))
        p.drawRoundedRect(QRectF(1, 1, 46, 46), 15, 15)
        p.setBrush(Qt.NoBrush)
        p.setPen(QPen(QColor(color), 2.9, Qt.SolidLine, Qt.RoundCap, Qt.RoundJoin))
        path = QPainterPath()
        it = iter(paths[index].split())

        def point():
            return QPointF(float(next(it)), float(next(it)))

        for op in it:
            if op == "M":
                path.moveTo(point())
            elif op == "L":
                path.lineTo(point())
            elif op == "C":
                path.cubicTo(point(), point(), point())
            else:
                path.closeSubpath()
        p.drawPath(path)
    return pix


def image(path):
    from engine import local_path
    from file_context import bounded_read
    from pathlib import Path

    p = local_path(Path(path))
    return thumbnail(bounded_read(p.parent, p.name, 8 * 1024 * 1024))


def thumbnail(data):
    from PySide6.QtCore import QBuffer, QIODevice

    if data.startswith(b"\x89PNG\r\n\x1a\n"):
        fmt = b"png"
    elif data.startswith(b"\xff\xd8\xff"):
        fmt = b"jpeg"
    elif data.startswith(b"RIFF") and data[8:12] == b"WEBP":
        fmt = b"webp"
    else:
        raise ValueError()
    buf = QBuffer()
    buf.setData(data)
    buf.open(QIODevice.ReadOnly)
    reader = QImageReader(buf, fmt)
    reader.setAutoDetectImageFormat(False)
    if reader.supportsAnimation() and reader.imageCount() != 1:
        raise ValueError()
    if bytes(reader.format()).lower() not in (b"png", b"webp", b"jpeg"):
        raise ValueError()
    size = reader.size()
    if not size.isValid() or size.width() * size.height() > 16000000:
        raise ValueError()
    reader.setAutoTransform(True)
    pix = QPixmap.fromImage(reader.read())
    if pix.isNull():
        raise ValueError()
    scaled = pix.scaled(96, 96, Qt.KeepAspectRatio, Qt.SmoothTransformation)
    # Paint into a fresh buffer to discard embedded text and EXIF.
    clean = QPixmap(scaled.size())
    clean.fill(Qt.transparent)
    painter = QPainter(clean)
    painter.drawPixmap(0, 0, scaled)
    painter.end()
    return clean
