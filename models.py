"""Explicit OpenAI-compatible model discovery. No background probes or completions."""

import copy, json, threading
from PySide6.QtCore import Signal
from httpx import InvalidURL
from PySide6.QtWidgets import (
    QDialog,
    QVBoxLayout,
    QHBoxLayout,
    QPushButton,
    QLineEdit,
    QListWidget,
    QCheckBox,
)
from engine import endpoint
from limits import receive, scrub
from timeline import label


def valid_id(value, key=""):
    return (
        isinstance(value, str)
        and 0 < len(value) <= 256
        and value.isprintable()
        and value == value.strip()
        and scrub(value, key) == value
        and "<" not in value
        and ">" not in value
    )


def model_ids(base, stop, get_key):
    base = endpoint(base)
    if scrub(base) != base:
        raise ValueError()
    if stop.is_set():
        raise InterruptedError()
    key = get_key(base)
    if stop.is_set():
        raise InterruptedError()
    if key and key in base:
        raise ValueError()
    headers = {"Authorization": "Bearer " + key} if key else {}
    body = b"".join(receive(base + "/models", stop, headers=headers))
    rows = json.loads(body)["data"]
    if not isinstance(rows, list):
        raise ValueError()
    return sorted(
        {r["id"] for r in rows if isinstance(r, dict) and valid_id(r.get("id"), key)},
        key=str.casefold,
    )


def failure(exc, t):
    code = getattr(getattr(exc, "response", None), "status_code", None)
    if code in (401, 403):
        return str(code) + t(
            " · Проверьте ключ в настройках профиля.",
            " · Check the key in profile settings.",
        )
    if code == 404:
        return "404" + t(
            " · Проверьте путь /v1 или введите ID вручную.",
            " · Check the /v1 path or enter a model ID manually.",
        )
    if code:
        return f"HTTP {code} · " + t(
            "Сервер отклонил запрос.", "Server rejected the request."
        )
    if isinstance(exc, (ValueError, TypeError, KeyError)):
        return t(
            "Не удалось прочитать список. Проверьте URL и формат OpenAI.",
            "Cannot read the list. Check the URL and OpenAI format.",
        )
    return t(
        "Нет соединения. Проверьте запуск сервера, адрес и порт.",
        "Connection failed. Check the server, address and port.",
    )


class Models(QDialog):
    ready = Signal(object, str)

    def __init__(self, w, get_key):
        super().__init__(w)
        self.w = w
        self.get_key = get_key
        self.i = i = w.people.currentRow()
        self.stop = threading.Event()
        self.busy = False
        t = w.t
        self.setWindowTitle(t("Подключение модели", "Model connection"))
        self.resize(min(670, w.width() - 30), min(650, w.height() - 46))
        layout = QVBoxLayout(self)
        title = label(t("Выберите модель", "Choose a model"))
        title.setStyleSheet("font-size:21px;font-weight:bold;color:" + w.log.accent)
        layout.addWidget(title)
        self.private = QCheckBox(
            t("Только для профиля ", "Only for ") + w.profile(i)[0]
        )
        self.private.setChecked(
            bool(w.cfg.get("routes", {}).get(str(i)) or w.override(i))
        )
        layout.addWidget(self.private)
        self.scope = label("")
        layout.addWidget(self.scope)
        presets = QHBoxLayout()
        layout.addLayout(presets)
        presets.addWidget(label("API base URL"), 1)
        self.buttons = []
        for title, url in [
            ("LM Studio", "http://127.0.0.1:1234/v1"),
            ("Ollama", "http://127.0.0.1:11434/v1"),
        ]:
            b = QPushButton(title)
            b.clicked.connect(lambda checked=False, v=url: self.base.setText(v))
            self.buttons.append(b)
            presets.addWidget(b)
        self.base = QLineEdit(w.address(i))
        self.base.setAccessibleName("API base URL")
        layout.addWidget(self.base)
        row = QHBoxLayout()
        layout.addLayout(row)
        self.key = QCheckBox(
            t("Отправить сохранённый ключ профиля", "Send saved profile key")
        )
        for check in (self.key, self.private):
            check.setStyleSheet(
                "QCheckBox::indicator{width:16px;height:16px;border:1px solid #8995a6;border-radius:5px;background:#1a2029} QCheckBox::indicator:checked{background:"
                + w.log.accent
                + ";border:2px solid #daecff}"
            )
        row.addWidget(self.key, 1)
        self.fetch = QPushButton(t("Получить список", "Load models"))
        row.addWidget(self.fetch)
        self.note = label("")
        self.note.setStyleSheet("color:#babfcc")
        layout.addWidget(self.note)
        self.items = QListWidget()
        self.items.setAccessibleName(t("Модели сервера", "Server models"))
        layout.addWidget(self.items, 1)
        self.model = QLineEdit()
        self.model.setPlaceholderText(
            t(
                "Выберите модель выше или введите её ID",
                "Select a model above or enter its ID",
            )
        )
        self.model.setAccessibleName("Model ID")
        layout.addWidget(self.model)
        actions = QHBoxLayout()
        layout.addLayout(actions)
        self.cancel = QPushButton(t("Отмена", "Cancel"))
        self.save = QPushButton(t("Сохранить модель", "Save model"))
        actions.addWidget(self.cancel)
        actions.addWidget(self.save)
        for b in self.findChildren(QPushButton):
            b.setAutoDefault(False)
        self.cancel.clicked.connect(self.reject)
        self.save.setStyleSheet(
            "background:" + w.log.accent + ";color:#101114;font-weight:600"
        )
        self.save.clicked.connect(self.accept)
        self.fetch.clicked.connect(self.request)
        self.items.currentTextChanged.connect(self.model.setText)
        self.base.textChanged.connect(self.changed)
        self.private.toggled.connect(self.scopeText)
        self.finished.connect(lambda *_: self.stop.set())
        self.ready.connect(self.loaded)
        self.scopeText()
        self.changed()
        current = w.override(i) or w.cfg["model"]
        if current != "local-model":
            self.model.setText(current)

    def scopeText(self):
        t = self.w.t
        self.scope.setText(
            t(
                "Остальные профили сохранят свои настройки.",
                "Other profiles keep their settings.",
            )
            if self.private.isChecked()
            else t(
                "Общий адрес и модель. Текущий профиль перейдёт на общие настройки.",
                "Default URL and model. The current profile will use these defaults.",
            )
        )

    def changed(self):
        self.key.setChecked(False)
        self.items.clear()
        self.model.clear()
        self.note.setText(
            self.w.t(
                "Список загружается по кнопке · GET /models. Файлы и чат не отправляются.",
                "Load with GET /models. No project files or chat are sent.",
            )
        )

    def toggle(self, active):
        self.busy = active
        for widget in [
            self.base,
            self.key,
            self.fetch,
            self.model,
            self.save,
            self.private,
            *self.buttons,
        ]:
            widget.setEnabled(not active)

    def request(self):
        if self.busy:
            return
        t = self.w.t
        try:
            base = endpoint(self.base.text().strip())
            if scrub(base) != base:
                raise ValueError()
        except (ValueError, InvalidURL):
            self.note.setText(
                t(
                    "Нужен HTTPS или локальный HTTP URL без параметров.",
                    "Use HTTPS or loopback HTTP without query parameters.",
                )
            )
            return
        self.toggle(True)
        self.items.blockSignals(True)
        self.items.clear()
        self.items.blockSignals(False)
        self.note.setText(t("Запрашиваю список…", "Loading models…"))
        use_key = self.key.isChecked()
        self.key.setChecked(False)
        get_key = self.get_key
        stop = self.stop

        def run():
            try:
                rows = model_ids(base, stop, get_key if use_key else lambda url: "")
                msg = (
                    (
                        t("Моделей найдено ", "Models found ")
                        + str(len(rows))
                        + t(" · выберите одну", " · select one")
                    )
                    if rows
                    else t(
                        "Список пуст. Загрузите модель на сервере или введите ID.",
                        "No models listed. Load a model on the server or enter its ID.",
                    )
                )
            except Exception as error:
                rows, msg = [], failure(error, t)
            if not stop.is_set():
                try:
                    self.ready.emit(rows, msg)
                except RuntimeError:
                    pass

        threading.Thread(target=run, daemon=True).start()

    def loaded(self, rows, msg):
        if self.stop.is_set():
            return
        self.toggle(False)
        self.items.addItems(rows)
        self.note.setText(msg)

    def accept(self):
        if self.busy:
            return
        w = self.w
        t = w.t
        i = self.i
        try:
            base = endpoint(self.base.text().strip())
            model = self.model.text().strip()
            if not valid_id(model) or scrub(base) != base:
                raise ValueError()
        except (ValueError, InvalidURL):
            self.note.setText(
                t("Проверьте адрес и ID модели.", "Check the URL and model ID.")
            )
            return
        staged = copy.deepcopy(w.cfg)
        routes = staged.setdefault("routes", {})
        overrides = staged.setdefault("models", {}).setdefault(base, {})
        if self.private.isChecked():
            routes[str(i)] = base
            overrides[str(i)] = model
        else:
            routes.pop(str(i), None)
            overrides.pop(str(i), None)
            staged.update(base=base, model=model)
        changed = w.cfg["base"] != staged["base"] or routes != w.cfg.get("routes", {})
        try:
            w.persist(staged)
        except OSError:
            self.note.setText(
                t(
                    "Не удалось сохранить. Проверьте доступ к папке настроек.",
                    "Cannot save. Check settings folder permissions.",
                )
            )
            return
        w.cfg = staged
        w.select(i)
        if changed and w.root:
            w.openProject(w.root)
        w.status.setText(
            t("Модель сохранена", "Model saved")
            if w.root
            else t("Модель сохранена · откройте проект", "Model saved · open a project")
        )
        super().accept()
