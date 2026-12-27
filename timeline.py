from PySide6.QtCore import Qt, QPropertyAnimation, QEasingCurve, QTimer
from PySide6.QtGui import QSyntaxHighlighter, QColor, QTextCharFormat
from PySide6.QtWidgets import (
    QScrollArea,
    QWidget,
    QVBoxLayout,
    QLabel,
    QPushButton,
    QPlainTextEdit,
    QGraphicsOpacityEffect,
)

verbs = {
    "page": ("Читаю строки", "Прочитаны строки"),
    "patch": ("Предложение замены", "Заменено"),
    "search": ("Поиск в проекте", "Результаты поиска"),
    "read": ("Читаю", "Прочитано"),
    "write": ("Предложение записи", "Записано"),
    "run": ("Команда", "Команда завершена"),
    "web": ("Запрос в интернет", "Результаты из сети"),
    "web_read": ("Читаю страницу", "Источник прочитан"),
}


english = {
    "search": ("Searching project", "Search results"),
    "read": ("Reading", "Read"),
    "page": ("Reading lines", "Lines read"),
    "patch": ("Proposed patch", "Patched"),
    "write": ("Proposed write", "Saved"),
    "run": ("Command", "Command finished"),
    "web": ("Web search", "Web results"),
    "web_read": ("Reading page", "Source read"),
}


class Diff(QSyntaxHighlighter):
    def highlightBlock(self, line):
        color = {"+": "#88d4a4", "-": "#ff939a", "@": "#78bcfa"}.get(line[:1])
        if color:
            fmt = QTextCharFormat()
            fmt.setForeground(QColor(color))
            fmt.setBackground(
                QColor(
                    "#18362d"
                    if line.startswith("+")
                    else "#40232a"
                    if line.startswith("-")
                    else "#1e3040"
                )
            )
            self.setFormat(0, len(line.encode("utf-16-le")) // 2, fmt)


def label(text):
    w = QLabel()
    w.setTextFormat(Qt.PlainText)
    w.setWordWrap(True)
    w.setTextInteractionFlags(Qt.TextSelectableByMouse | Qt.TextSelectableByKeyboard)
    w.setText(text)
    return w


class Timeline(QScrollArea):
    en = False

    @property
    def actions(self):
        return english if self.en else verbs

    def __init__(self):
        super().__init__()
        self.setWidgetResizable(True)
        self.setAccessibleName("История сообщений и действий")
        self.body = QWidget()
        self.setWidget(self.body)
        self.box = QVBoxLayout(self.body)
        self.box.setContentsMargins(18, 16, 18, 16)
        self.box.setSpacing(9)
        self.box.setAlignment(Qt.AlignTop)
        self.setStyleSheet("QScrollArea{border:none}")
        self.follow = True
        self.verticalScrollBar().rangeChanged.connect(self.scroll)
        self.verticalScrollBar().valueChanged.connect(self.track)
        self.accent = "#56bafa"
        self.motion = True
        self.cards = []
        self.current = None
        self.pending = None
        self.empty = label("")
        self.empty.setStyleSheet("color:#b7b9c2;padding:24px;font-size:16px")
        self.box.addWidget(self.empty)
        self.flush = QTimer(self)
        self.flush.setInterval(40)
        self.flush.timeout.connect(self.render)

    def track(self, value):
        self.follow = value >= self.verticalScrollBar().maximum() - 20

    def scroll(self, lo, hi):
        if self.follow:
            self.verticalScrollBar().setValue(hi)

    def clear(self):
        self.flush.stop()
        while self.box.count() > 1:
            w = self.box.takeAt(1).widget()
            w.hide()
            w.deleteLater()
        self.current = self.pending = None
        self.cards = []
        self.empty.show()
        self.follow = True

    def setPlaceholderText(self, s):
        self.empty.setText(s)

    def add(self, w):
        self.empty.hide()
        self.box.addWidget(w)

    def message(self, name, text="", user=False):
        self.render()
        self.current = None
        if not user:
            title = label("✦   " + name)
            title.setStyleSheet(
                "font-weight:600;color:" + self.accent + ";padding-top:12px"
            )
            self.add(title)
        if user:
            w = label(text)
            w.setAccessibleName("You" if self.en else "Вы")
            w.setStyleSheet(
                "background:#23262c;border-radius:14px;padding:16px;font-size:15px"
            )
            self.add(w)
        elif text:
            self.stream(text)
            self.render()

    def stream(self, text):
        if self.current is None:
            self.current = label("")
            self.current.setStyleSheet("font-size:16px;padding-bottom:12px")
            self.add(self.current)
            self.chunks = []
        self.chunks.append(text)
        if not self.flush.isActive():
            self.flush.start()

    def render(self):
        self.flush.stop()
        if self.current is not None:
            self.current.setText("".join(self.chunks))

    def begin(self, desc):
        self.render()
        self.current = None
        n, _, detail = desc.partition("  ")
        b = QPushButton()
        b.setCursor(Qt.PointingHandCursor)
        b.setMinimumWidth(0)
        b.setStyleSheet(
            "QPushButton{text-align:left;background:#1b1d22;color:#b8bdc9;padding:10px;border-radius:9px} QPushButton:hover,QPushButton:focus{background:#292d36}"
        )
        self.add(b)
        self.pending = (b, n, detail)
        self.pulse(0)
        return self.actions[n][0] + "  " + detail

    def pulse(self, tick):
        if self.pending:
            b, n, d = self.pending
            b.setText(
                ("◐◓◑◒"[tick % 4] if self.motion else "•")
                + "   "
                + self.actions[n][0]
                + "   "
                + d[:54].replace("&", "&&")
            )

    def complete(self, out=None, error=False):
        if not self.pending:
            return
        b, n, d = self.pending
        self.pending = None
        failure = (
            out is None or error or (n == "run" and not out.startswith("exit 0\n"))
        )
        status = (
            "Прервано" if out is None else "Ошибка" if failure else self.actions[n][1]
        )
        if n in ("write", "patch") and out == "Unchanged":
            status = "Без изменений"
        if n == "run" and out and not error:
            status += "  ·  " + out.splitlines()[0]
        if n == "search" and not d:
            d = "Список файлов"
        if self.en:
            status = {
                "Прервано": "Interrupted",
                "Ошибка": "Error",
                "Без изменений": "Unchanged",
            }.get(status, status.replace("Ошибка  ·", "Error  ·"))
            if n == "search" and not self.pending and d == "Список файлов":
                d = "File list"
        summary = (
            ("×  " if failure else "✓  ") + status + "     " + d[:48].replace("&", "&&")
        )
        b.setText(summary + "     ›")
        b.setAccessibleName(summary)
        if out is None:
            b.setEnabled(False)
        if failure:
            b.setStyleSheet("text-align:left;color:#ff9aa2;background:#331e24")
        if out is not None:
            view = QPlainTextEdit(out)
            view.setAccessibleName(status + " " + d)
            view.setReadOnly(True)
            view.setFixedHeight(min(220, 64 + out.count("\n") * 19))
            view.setStyleSheet(
                "font-family:Consolas,monospace;background:#16181d;color:#d5d8de"
            )
            self.add(view)
            self.cards.append((b, view))
            b.setCheckable(True)
            b.toggled.connect(view.setVisible)
            b.toggled.connect(
                lambda on: b.setText(summary + ("     ⌄" if on else "     ›"))
            )
            view.hide()
            if failure:
                b.setChecked(True)
        if self.motion:
            effect = QGraphicsOpacityEffect(b)
            b.setGraphicsEffect(effect)
            anim = QPropertyAnimation(effect, b"opacity", b)
            anim.setDuration(480)
            anim.setStartValue(0.45)
            anim.setEndValue(1.0)
            anim.setEasingCurve(QEasingCurve.OutCubic)
            b.anim = anim
            anim.start()

    def toPlainText(self):
        self.render()
        return "\n".join(
            self.box.itemAt(i).widget().text()
            for i in range(1, self.box.count())
            if isinstance(self.box.itemAt(i).widget(), QLabel)
        )
