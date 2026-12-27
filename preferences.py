import copy, re
from PySide6.QtWidgets import (
    QDialog,
    QFormLayout,
    QVBoxLayout,
    QHBoxLayout,
    QWidget,
    QTabWidget,
    QLineEdit,
    QCheckBox,
    QPushButton,
    QPlainTextEdit,
    QComboBox,
    QFileDialog,
)
from pathlib import Path
from webtools import WIKIS
from engine import endpoint
from limits import scrub
from profiles import image
from portraits import Portraits, install
from timeline import label


def probe(base, model, stop, get_key):
    from models import model_ids

    return model in model_ids(base, stop, get_key)


class Preferences(QDialog):
    def __init__(self, w):
        super().__init__(w)
        self.w = w
        self.i = i = w.people.currentRow()
        t = w.t
        self.setWindowTitle(t("Canterlot Studio • Настройки", "Canterlot Studio • Settings"))
        self.resize(600, 480)
        outer = QVBoxLayout(self)
        tabs = QTabWidget()
        outer.addWidget(tabs)

        def tab(title):
            page = QWidget()
            tabs.addTab(page, title)
            layout = QFormLayout(page)
            layout.setSpacing(12)
            return layout

        profile = tab(t("Профиль", "Profile"))
        api = tab(t("Подключение", "Connection"))
        group = tab(t("Команда", "Team"))
        web_tab = tab(t("Интернет", "Web"))
        self.tabs = tabs
        name, role, color, prompt = w.profile(i)
        profile.addRow(label(name))
        self.role = QLineEdit(role)
        self.role.setMaxLength(36)
        profile.addRow(t("Роль", "Role"), self.role)
        self.override = QLineEdit(w.override(i))
        self.override.setPlaceholderText(
            t("По умолчанию", "Use default") + " · " + w.cfg["model"]
        )
        profile.addRow(t("Модель", "Model ID"), self.override)
        self.prompt = QPlainTextEdit(prompt)
        self.prompt.setTabChangesFocus(True)
        self.prompt.setMaximumHeight(100)
        profile.addRow(t("Инструкции", "Instructions"), self.prompt)
        self.tint = QLineEdit(color)
        profile.addRow("RGB hex", self.tint)
        controls = QHBoxLayout()
        avatar = QPushButton(t("Импорт PNG / WebP / JPEG", "Import PNG / WebP / JPEG"))
        reset = QPushButton(t("Символ", "Use symbol"))
        controls.addWidget(avatar)
        controls.addWidget(reset)
        profile.addRow(t("Аватар", "Avatar"), controls)
        self.pic = None
        self.batch = {}
        self.bulk = QPushButton(
            t("Портреты из папки или ZIP…", "Portraits from folder or ZIP…")
        )
        profile.addRow(self.bulk)

        def batch_label():
            self.bulk.setText(
                t("Портреты из папки или ZIP…", "Portraits from folder or ZIP…")
                + (("  ·  " + str(len(self.batch))) if self.batch else "")
            )

        def import_set():
            dlg = Portraits(self, w)
            if dlg.exec() == QDialog.Accepted:
                self.batch = dlg.selected()
                if i in self.batch:
                    self.pic = None
                    avatar.setText(t("Из пакета", "From batch"))
                else:
                    if self.pic is None:
                        avatar.setText(
                            t("Импорт PNG / WebP / JPEG", "Import PNG / WebP / JPEG")
                        )
                batch_label()
            dlg.deleteLater()

        self.bulk.clicked.connect(import_set)

        def pick():
            path = QFileDialog.getOpenFileName(
                self, t("Аватар", "Avatar"), "", "Images (*.png *.webp *.jpg *.jpeg)"
            )[0]
            if path:
                self.batch.pop(i, None)
                batch_label()
                self.pic = path
                avatar.setText(Path(path).name[:28])

        def clear():
            self.batch.pop(i, None)
            batch_label()
            self.pic = False
            avatar.setText(t("Вернуть символ", "Restore symbol"))

        avatar.clicked.connect(pick)
        reset.clicked.connect(clear)
        self.motion = QCheckBox(t("Анимация действий", "Animate tool activity"))
        self.motion.setObjectName("animateToolActivity")
        self.motion.setChecked(w.log.motion)
        profile.addRow(self.motion)
        self.fields = {}
        for key, title in [
            ("base", t("Общий URL", "Default URL")),
            ("model", t("Общая модель", "Default model")),
        ]:
            f = QLineEdit(w.cfg[key])
            self.fields[key] = f
            api.addRow(title, f)
        self.search_provider = QComboBox()
        self.search_provider.addItem(t("Выключен", "Off"), "")
        self.search_provider.addItem("SearXNG", "custom")
        for lang, url in WIKIS.items():
            self.search_provider.addItem("Wikipedia • " + lang.upper(), url)
        saved = w.cfg.get("web", "")
        selection = saved if saved in WIKIS.values() or not saved else "custom"
        self.search_provider.setCurrentIndex(self.search_provider.findData(selection))
        web_tab.addRow(t("Поиск", "Search provider"), self.search_provider)
        custom = self.fields["web"] = QLineEdit(saved if selection == "custom" else "")
        custom.setPlaceholderText("https://…/search")
        custom.setEnabled(selection == "custom")
        self.search_provider.currentIndexChanged.connect(
            lambda: custom.setEnabled(self.search_provider.currentData() == "custom")
        )
        web_tab.addRow("SearXNG URL", custom)
        self.web_read = QCheckBox(
            t("Читать публичные HTTPS-страницы", "Read public HTTPS pages")
        )
        self.web_read.setChecked(w.cfg.get("web_read") is True)
        web_tab.addRow(self.web_read)
        web_tab.addRow(
            label(
                t(
                    "Поиск отправляет только согласованный запрос. Wikipedia ищет лишь по энциклопедии. Для перехода на сайт нужно отдельное подтверждение; текст получает активная модель.",
                    "Only the approved query goes to the search provider. Wikipedia searches its encyclopedia only. Each page needs separate approval; its text is sent to the active model.",
                )
            )
        )
        self.personal = QLineEdit(w.cfg.get("routes", {}).get(str(i), ""))
        self.personal.setPlaceholderText(
            t("Пусто — общий URL", "Blank uses default URL")
        )
        api.addRow(name, self.personal)
        local = QHBoxLayout()
        for title, url in [
            ("LM Studio", "http://127.0.0.1:1234/v1"),
            ("Ollama", "http://127.0.0.1:11434/v1"),
        ]:
            preset = QPushButton(title)
            preset.clicked.connect(
                lambda checked=False, url=url: self.personal.setText(url)
            )
            local.addWidget(preset)
        api.addRow(t("Локальный URL", "Local URL"), local)
        self.password = QLineEdit()
        self.password.setEchoMode(QLineEdit.Password)
        self.password.setPlaceholderText(
            t(
                "Пусто — оставить ключ для этого URL",
                "Leave blank to keep key for this URL",
            )
        )
        api.addRow("Windows Vault", self.password)
        self.forget = QCheckBox(
            t(
                "Удалить ключ этого профиля и URL при сохранении",
                "Remove this profile and URL’s key when saving",
            )
        )
        self.forget.setToolTip(
            t(
                "Удалится только локальная запись, не ключ у провайдера.",
                "Only the local credential is removed; the provider key is not revoked.",
            )
        )
        api.addRow(self.forget)

        def forget_changed(on):
            if on:
                self.password.clear()
            self.password.setEnabled(not on)

        self.forget.toggled.connect(forget_changed)

        def change():
            self.forget.setChecked(False)
            self.password.clear()
            self.override.clear()
            try:
                self.override.setText(
                    w.override(
                        i,
                        endpoint(
                            self.personal.text().strip()
                            or self.fields["base"].text().strip()
                        ),
                    )
                )
            except Exception:
                pass

        self.fields["base"].textChanged.connect(change)
        self.personal.textChanged.connect(change)
        api.addRow(
            label(
                t(
                    "Ключ только для этого профиля и полного URL. Смена URL очищает ввод ключа. Для проверки сохраните настройки и нажмите «Проверить» рядом с адресом. Только GET /models.",
                    "Key scoped to this profile and exact URL. Changing the URL clears the key field. Save and click Check next to the address to send only GET /models.",
                )
            )
        )
        self.positions = []
        for j, caption in enumerate(
            [
                t("Планирует", "Plan"),
                t("Выполняет", "Implement"),
                t("Проверяет", "Review"),
            ]
        ):
            if j == 1:
                group.addRow(
                    caption,
                    label(name + " · " + t("выбранный профиль", "active profile")),
                )
                continue
            combo = QComboBox()
            for k in range(11):
                combo.addItem(w.people.item(k).icon(), w.profile(k)[0])
            combo.setCurrentIndex(
                w.cfg.get("planner" if j == 0 else "reviewer", 8 if j == 0 else 9)
            )
            group.addRow(caption, combo)
            self.positions.append(combo)
        group.addRow(
            label(
                t(
                    "Первый и последний этапы могут только искать и читать. Участники получают задачу, историю и итог предыдущего этапа. Проверьте адреса перед отправкой.",
                    "Planning and review are read-only. Participants receive the task, history and previous stage summary. Check destinations before sending.",
                )
            )
        )
        self.error = label("")
        self.error.setStyleSheet("color:#ff9aa2")
        outer.addWidget(self.error)
        row = QHBoxLayout()
        outer.addLayout(row)
        cancel = QPushButton(t("Отмена", "Cancel"))
        cancel.clicked.connect(self.reject)
        row.addWidget(cancel)
        save = QPushButton(t("Сохранить", "Save"))
        save.setDefault(True)
        save.clicked.connect(self.accept)
        row.addWidget(save)
        for b in self.findChildren(QPushButton):
            if b != save:
                b.setAutoDefault(False)

    def accept(self):
        w = self.w
        t = w.t
        i = self.i
        try:
            params = {k: x.text().strip() for k, x in self.fields.items()}
            base = params["base"] = endpoint(params["base"])
            personal = self.personal.text().strip()
            if personal:
                personal = endpoint(personal)
            target_url = personal or base
            provider = self.search_provider.currentData()
            params["web"] = (
                endpoint(params["web"]) if provider == "custom" else provider
            )
            role = self.role.text().strip()
            prompt = self.prompt.toPlainText().strip()
            model = self.override.text().strip()
            color = self.tint.text().strip()
            if (
                not role
                or not prompt
                or not params["model"]
                or not re.fullmatch("[a-fA-F0-9]{6}", color)
            ):
                raise ValueError()
            secret = self.password.text()
            for field in [*params.values(), personal, role, model, prompt]:
                if scrub(field, secret) != field:
                    raise ValueError()
            if len(prompt) > 3000:
                raise ValueError()
            pix = image(self.pic) if self.pic else None
            staged = copy.deepcopy(w.cfg)
            routes = staged.setdefault("routes", {})
            changed = w.cfg["base"] != base or routes.get(str(i), "") != personal
            if personal:
                routes[str(i)] = personal
            else:
                routes.pop(str(i), None)
            _, oldrole, _, oldprompt = w.profile(i)
            record = list(w.cfg["team"][i])
            if role != oldrole:
                record[1] = role
            if prompt != oldprompt:
                record[3] = prompt
            record[2] = color
            staged["team"][i] = record
            staged.update(
                params,
                web_read=self.web_read.isChecked(),
                planner=self.positions[0].currentIndex(),
                reviewer=self.positions[1].currentIndex(),
                motion=self.motion.isChecked(),
            )
            staged.setdefault("models", {}).setdefault(target_url, {})[str(i)] = model
            w.persist(staged)
        except Exception:
            self.error.setText(
                t(
                    "Настройки не сохранены. Ключ не менялся.",
                    "Settings were not saved. The credential was not changed.",
                )
            )
            return
        w.cfg = staged
        w.log.motion = self.motion.isChecked()
        try:
            changes = dict(self.batch)
            if self.pic is False:
                changes[i] = None
            elif pix:
                changes[i] = pix
            install(w.home, changes)
        except Exception:
            self.error.setText(
                t(
                    "Настройки сохранены. Не удалось изменить аватар. Ключ не менялся.",
                    "Settings saved. Avatar update failed. The credential was not changed.",
                )
            )
            artwork_ok = False
        else:
            artwork_ok = True
        w.populate(i)
        if changed and w.root:
            w.openProject(w.root)
        if not artwork_ok:
            return
        try:
            slot = w.credential(i, target_url)
            if self.forget.isChecked():
                w.forgetKey(slot)
            elif secret:
                w.saveKey(slot, secret)
        except Exception:
            self.error.setText(
                t(
                    "Настройки сохранены. Windows Vault не подтвердил изменение ключа. Повторите или проверьте запись в диспетчере учётных данных.",
                    "Settings saved. Windows Vault could not confirm the credential change. Retry or check Credential Manager.",
                )
            )
            return
        self.password.clear()
        super().accept()
