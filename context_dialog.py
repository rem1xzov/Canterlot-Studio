"""Private attachment picker and one-turn confirmation. No provider work here."""
from PySide6.QtWidgets import (QDialog, QVBoxLayout, QHBoxLayout, QPushButton,
    QDialogButtonBox, QListWidget, QPlainTextEdit, QFileDialog)
from PySide6.QtCore import Qt
from timeline import label
from file_context import ContextError, prepare, select_names


def error_text(t, code):
    messages = {
        "path": ("Нужен обычный файл внутри проекта, без ссылок или скрытых папок.", "Choose a regular file inside the workspace, not a link or hidden path."),
        "type": ("Нужен исходник или документ UTF-8 без управляющих символов.", "Choose a supported source or plain UTF-8 document without control characters."),
        "size": ("Файл больше 8 КиБ. Выберите меньший файл.", "File exceeds 8 KiB. Choose a smaller file."),
        "count": ("Можно приложить до четырёх файлов.", "Attach up to four files."),
        "budget": ("Вложения превышают 12 КиБ в запросе. Уберите один файл.", "Attachments exceed 12 KiB on the wire. Remove a file."),
        "private": ("Похоже на секрет. Содержимое не приложено.", "Possible secret. Contents not attached."),
    }
    return t(*messages.get(code, messages["path"]))


class FilesDialog(QDialog):
    def __init__(self, w, names):
        super().__init__(w)
        self.root, self.t = w.root, w.t
        self.setWindowTitle(w.t("Файлы для сообщения", "Files for this message"))
        self.setMinimumWidth(min(510, w.width()-40))
        outer = QVBoxLayout(self)
        outer.addWidget(label(w.t("До 4 файлов из проекта · только на один запрос", "Up to 4 workspace files · this turn only")))
        self.files = QListWidget()
        self.files.addItems(list(names))
        self.files.setAccessibleName(w.t("Выбранные файлы", "Selected files"))
        outer.addWidget(self.files)
        self.note = label("")
        self.note.setWordWrap(True)
        outer.addWidget(self.note)
        actions = QHBoxLayout()
        outer.addLayout(actions)
        self.add = QPushButton(w.t("Добавить…", "Add files…"))
        self.remove = QPushButton(w.t("Убрать", "Remove"))
        actions.addWidget(self.add)
        actions.addWidget(self.remove)
        self.add.clicked.connect(self.pick)
        self.remove.clicked.connect(self.unpick)
        self.files.currentRowChanged.connect(lambda i: self.remove.setEnabled(i >= 0))
        self.remove.setEnabled(False)
        buttons = QDialogButtonBox(QDialogButtonBox.Cancel | QDialogButtonBox.Ok)
        buttons.button(QDialogButtonBox.Cancel).setText(w.t("Отмена", "Cancel"))
        buttons.button(QDialogButtonBox.Ok).setText(w.t("Готово", "Done"))
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        outer.addWidget(buttons)

    def names(self):
        return tuple(self.files.item(i).text() for i in range(self.files.count()))

    def pick(self):
        chosen, _ = QFileDialog.getOpenFileNames(self, self.t("Файлы проекта", "Workspace files"), str(self.root))
        if not chosen:
            return
        try:
            names = select_names(self.root, self.names(), chosen)
            prepare(self.root, names)
        except ContextError as e:
            self.note.setText(error_text(self.t, str(e)))
            return
        self.files.clear()
        self.files.addItems(list(names))
        self.files.setCurrentRow(len(names)-1)
        self.note.clear()

    def unpick(self):
        if self.files.currentRow() >= 0:
            self.files.takeItem(self.files.currentRow())
            self.note.clear()


def confirm_packet(w, packet, routes):
    t = w.t
    dialog = QDialog(w)
    dialog.setWindowTitle(t("Проверить вложения", "Review attachments"))
    dialog.resize(min(750, w.width()-40), min(545,w.height()-50))
    box = QVBoxLayout(dialog)
    header = label(t("Получатели этого запроса", "Recipients for this turn"))
    box.addWidget(header)
    for route in routes:
        item = label(route)
        item.setTextInteractionFlags(Qt.TextSelectableByMouse)
        item.setWordWrap(True)
        box.addWidget(item)
    box.addWidget(label(t("Точный JSON вложений · только для текущего задания", "Exact attachment JSON · this task only")))
    preview = QPlainTextEdit()
    preview.setPlainText(packet.payload)
    preview.setReadOnly(True)
    preview.setAccessibleName(t("Отправляемые файлы", "Outgoing files"))
    box.addWidget(preview, 1)
    note = label(t("Проверьте текст сами: фильтр не распознаёт все секреты. Задача, разрешённая история и результаты инструментов передаются отдельно.",
                   "Review the text yourself: not every secret is detectable. Your task, eligible history and tool results are sent separately."))
    note.setWordWrap(True)
    box.addWidget(note)
    controls = QDialogButtonBox(QDialogButtonBox.Cancel)
    cancel = controls.button(QDialogButtonBox.Cancel)
    cancel.setText(t("Отмена", "Cancel"))
    approve = controls.addButton(t("Отправить один раз", "Send once"), QDialogButtonBox.AcceptRole)
    approve.setAutoDefault(False)
    cancel.setDefault(True)
    controls.accepted.connect(dialog.accept)
    controls.rejected.connect(dialog.reject)
    box.addWidget(controls)
    return dialog.exec() == QDialog.Accepted
