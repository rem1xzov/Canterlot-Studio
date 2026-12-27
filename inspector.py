"""Local-only project browser. No actions are exposed to model tools."""

import threading
from PySide6.QtCore import Qt, Signal
from PySide6.QtGui import QTextCursor
from PySide6.QtWidgets import (
    QDialog,
    QVBoxLayout,
    QHBoxLayout,
    QPushButton,
    QTabBar,
    QSplitter,
    QPlainTextEdit,
    QLineEdit,
    QListWidget,
    QListWidgetItem,
    QDialogButtonBox,
)
from engine import safe, read
from project import search, GitView
from checkpoints import Conflict
from timeline import Diff, label
from file_context import select_names, prepare, ContextError, MAX_FILES
from context_dialog import error_text


class Inspector(QDialog):
    ready = Signal(int, object)

    def __init__(self, w, journal, tab=0):
        super().__init__(w)
        self.w = w
        self.root = w.root
        self.journal = journal
        self.git = GitView(self.root)
        self.t = t = w.t
        self.serial = 0
        self.stop = threading.Event()
        self.setWindowTitle("Canterlot Studio   /   " + str(self.root))
        self.resize(min(1110, w.width() - 34), min(740, w.height() - 52))
        stack = QVBoxLayout(self)
        top = QHBoxLayout()
        stack.addLayout(top)
        self.tabs = QTabBar()
        self.tabs.setAccessibleName(t("Проект", "Project"))
        for text in (
            t("Файлы", "Files"),
            t("Git · Изменения", "Git · Changes"),
            t("Откат Canterlot Studio", "Undo Canterlot Studio"),
        ):
            self.tabs.addTab(text)
        self.tabs.setCurrentIndex(tab)
        top.addWidget(self.tabs)
        top.addStretch()
        refresh = QPushButton(t("Обновить", "Refresh"))
        refresh.setAutoDefault(False)
        refresh.clicked.connect(self.reload)
        top.addWidget(refresh)
        self.query = QLineEdit()
        self.query.setPlaceholderText(
            t(
                "Имя файла или текст в проекте  ·  Enter",
                "Filename or text in project  ·  Enter",
            )
        )
        self.query.setAccessibleName(self.query.placeholderText())
        self.query.returnPressed.connect(self.reload)
        stack.addWidget(self.query)
        split = QSplitter(Qt.Horizontal)
        stack.addWidget(split, 1)
        self.items = QListWidget()
        self.items.setAccessibleName(t("Результаты", "Results"))
        split.addWidget(self.items)
        self.preview = QPlainTextEdit()
        self.preview.setReadOnly(True)
        self.preview.setAccessibleName(t("Предпросмотр", "Preview"))
        self.preview.setLineWrapMode(QPlainTextEdit.NoWrap)
        self.preview.setStyleSheet(
            "background:#14171c;font-family:Consolas,monospace;padding:10px;font-size:14px"
        )
        self.highlight = Diff(self.preview.document())
        split.addWidget(self.preview)
        split.setSizes([280, 720])
        self.note = label("")
        self.note.setStyleSheet("color:#bfc7d4")
        stack.addWidget(self.note)
        bottom = QHBoxLayout()
        stack.addLayout(bottom)
        self.status = label("")
        bottom.addWidget(self.status, 1)
        self.attach = QPushButton()
        self.attach.setAutoDefault(False)
        self.attach.clicked.connect(self.toggleContext)
        bottom.addWidget(self.attach)
        self.undo = QPushButton(t("Проверить откат…", "Review undo…"))
        self.undo.setAutoDefault(False)
        self.undo.clicked.connect(self.rollback)
        bottom.addWidget(self.undo)
        close = QPushButton(t("Закрыть", "Close"))
        close.setAutoDefault(False)
        close.clicked.connect(self.reject)
        bottom.addWidget(close)
        self.tabs.currentChanged.connect(self.reload)
        self.items.currentItemChanged.connect(self.select)
        self.ready.connect(self.display)
        self.finished.connect(self.shutdown)
        self.reload()

    def contextLabel(self):
        item = self.items.currentItem()
        self.attach.setVisible(self.tabs.currentIndex() != 2)
        self.attach.setEnabled(bool(item))
        selected = item and item.data(Qt.UserRole)[0] in self.w.fileNames
        self.attach.setText(
            (
                self.t("Убрать из контекста", "Detach")
                if selected
                else self.t("@ В контекст", "@ Attach")
            )
            + "  ·  "
            + str(len(self.w.fileNames))
            + "/"
            + str(MAX_FILES)
        )
        self.attach.setToolTip(
            self.t(
                "Файл рабочей папки на один запрос · проверка перед отправкой",
                "Working tree file for one turn · preview before sending",
            )
        )

    def toggleContext(self):
        item = self.items.currentItem()
        if not item or self.tabs.currentIndex() == 2 or self.w.busy:
            return
        name = item.data(Qt.UserRole)[0]
        current = self.w.fileNames
        if name in current:
            self.w.fileNames = tuple(x for x in current if x != name)
        else:
            try:
                chosen = select_names(self.root, current, [self.root / name])
                self.w.fileNames = prepare(self.root, chosen).names
            except ContextError as e:
                self.summary = error_text(self.t, str(e))
                self.status.setText(self.summary)
                return
        self.contextLabel()
        self.w.updateFiles()
        self.summary = (
            self.t("В контексте ", "Attached ")
            + str(len(self.w.fileNames))
            + self.t(" · только для следующего запроса", " · next turn only")
        )
        self.status.setText(self.summary)

    def shutdown(self, *args):
        self.stop.set()
        self.serial += 1

    def launch(self, fn):
        self.shutdown()
        serial = self.serial
        stop = self.stop = threading.Event()
        self.status.setText(self.t("Загрузка…", "Loading…"))

        def worker():
            try:
                result = fn(stop)
            except Exception:
                result = None
            if not stop.is_set():
                try:
                    self.ready.emit(serial, result)
                except RuntimeError:
                    pass

        threading.Thread(target=worker, daemon=True).start()

    def reload(self, *args):
        self.shutdown()
        self.items.clear()
        self.contextLabel()
        self.preview.clear()
        self.undo.setEnabled(False)
        tab = self.tabs.currentIndex()
        self.query.setVisible(tab == 0)
        self.undo.setVisible(tab == 2)
        self.highlight.setDocument(None if tab == 0 else self.preview.document())
        t = self.t
        if tab == 0:
            self.note.setText(
                t(
                    "Только локальный просмотр. Поиск по имени и содержимому UTF-8 до 1 МБ.",
                    "Local preview only. Search filenames and UTF-8 text up to 1 MB.",
                )
            )
            q = self.query.text()
            self.launch(lambda stop: ("list", *search(self.root, q, stop)))
            self.query.setFocus()
        elif tab == 1:
            self.note.setText(
                t(
                    "Первая колонка — индекс, вторая — рабочая папка. ?? — новый файл. Скрытые пути исключены.",
                    "First column: index. Second: working tree. ?? means untracked. Hidden paths excluded.",
                )
            )
            self.launch(lambda stop: ("list", *self.git.status(stop)))
        else:
            self.note.setText(
                t(
                    "Только подтверждённые правки этой сессии в памяти. Команды и индекс Git не откатываются.",
                    "Only reviewed file edits in this in-memory session. Commands and Git index are not reverted.",
                )
            )
            self.display(
                self.serial, ("list", [(x.path, x) for x in self.journal.entries], 0)
            )

    def display(self, serial, result):
        if serial != self.serial:
            return
        t = self.t
        tab = self.tabs.currentIndex()
        if result is None:
            self.status.setText(
                t(
                    "Git недоступен. Откройте корень обычного локального репозитория и проверьте Git в PATH.",
                    "Git unavailable. Select a regular local repository root and check Git on PATH.",
                )
                if tab == 1
                else t("Просмотр недоступен", "Preview unavailable")
            )
            return
        kind, data, extra = result
        if kind == "text":
            self.preview.setPlainText(data)
            self.status.setText(self.summary)
            if extra:
                line = self.preview.document().findBlockByNumber(extra - 1)
                if line.isValid():
                    cursor = QTextCursor(line)
                    cursor.select(QTextCursor.LineUnderCursor)
                    self.preview.setTextCursor(cursor)
                    self.preview.centerCursor()
            return
        for i, (name, detail) in enumerate(data):
            if tab == 0:
                caption = name + (f"   ·   {detail}" if detail else "")
            elif tab == 1:
                caption = detail.replace(" ", "·") + "    " + name
            else:
                caption = ("±  " if detail.before else "+  ") + name
            item = QListWidgetItem(caption)
            item.setData(Qt.UserRole, (name, detail))
            self.items.addItem(item)
        self.summary = t("Найдено ", "Results ") + str(len(data))
        if extra:
            self.summary += t(
                "   ·   показана часть результатов", "   ·   partial results"
            )
        if not data and not extra:
            self.summary = [
                t("Совпадений нет", "No matches"),
                t("Нет видимых изменений", "No visible changes"),
                t("Нет правок для отката", "No edits available"),
            ][tab]
        self.status.setText(self.summary)
        if data:
            self.items.setCurrentRow(0)

    def select(self, item, *args):
        self.contextLabel()
        self.preview.clear()
        self.undo.setEnabled(False)
        if not item:
            return
        name, detail = item.data(Qt.UserRole)
        tab = self.tabs.currentIndex()
        t = self.t
        if tab == 2:
            self.preview.setPlainText(detail.proposal())
            try:
                self.journal.verify(detail)
            except Conflict:
                self.status.setText(
                    t(
                        "Конфликт · файл изменился. Откат заблокирован.",
                        "Conflict · file changed. Undo blocked.",
                    )
                )
                return
            self.undo.setEnabled(True)
            self.status.setText(self.summary)
            return

        def fetch(stop):
            if tab == 0 or detail == "??":
                return "text", read(safe(self.root, name)), detail if tab == 0 else 0
            sections = []
            for staged, title in [
                (True, t("ИНДЕКС", "STAGED")),
                (False, t("РАБОЧАЯ ПАПКА", "WORKING TREE")),
            ]:
                delta = self.git.diff(name, stop, staged)
                if delta:
                    sections.append("━━  " + title + "  ━━\n\n" + delta)
            return (
                "text",
                "\n".join(sections)
                or t(
                    "Нет текстового diff. Обновите список.",
                    "No text diff. Refresh the list.",
                ),
                0,
            )

        self.launch(fetch)

    def rollback(self):
        if self.tabs.currentIndex() != 2 or not self.items.currentItem():
            return
        entry = self.items.currentItem().data(Qt.UserRole)[1]
        t = self.t

        def confirm(proposal):
            dlg = QDialog(self)
            dlg.setWindowTitle("Review · " + entry.path)
            dlg.resize(min(760, self.width() - 40), min(570, self.height() - 45))
            layout = QVBoxLayout(dlg)
            layout.addWidget(
                label(
                    t(
                        "Вернуть содержимое до правки Canterlot Studio?",
                        "Restore the contents before this edit?",
                    )
                    if entry.before
                    else t(
                        "Убрать созданный Canterlot Studio файл из проекта?",
                        "Remove the file created by Canterlot Studio?",
                    )
                )
            )
            box = QPlainTextEdit(proposal)
            box.setReadOnly(True)
            box.diff = Diff(box.document())
            layout.addWidget(box)
            buttons = QDialogButtonBox(QDialogButtonBox.Cancel)
            allow = buttons.addButton(
                t("Подтвердить откат", "Confirm undo"), QDialogButtonBox.AcceptRole
            )
            allow.setAutoDefault(False)
            cancel = buttons.button(QDialogButtonBox.Cancel)
            cancel.setText(t("Отмена", "Cancel"))
            cancel.setDefault(True)
            buttons.accepted.connect(dlg.accept)
            buttons.rejected.connect(dlg.reject)
            layout.addWidget(buttons)
            return dlg.exec() == QDialog.Accepted

        try:
            self.journal.undo(entry, confirm)
        except InterruptedError:
            self.status.setText(t("Отменено", "Cancelled"))
            return
        except (ValueError, OSError):
            self.status.setText(
                t(
                    "Откат заблокирован. Проверьте файл и права доступа.",
                    "Undo blocked. Check file and permissions.",
                )
            )
            self.undo.setEnabled(False)
            return
        self.reload()
        self.status.setText(t("Откат выполнен · ", "Reverted · ") + entry.path)
