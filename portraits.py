"""Local portrait import. Archive names never become output paths."""

import io, os, re, stat, struct, tempfile, zipfile
from pathlib import Path
from PySide6.QtWidgets import (
    QDialog,
    QVBoxLayout,
    QHBoxLayout,
    QComboBox,
    QPushButton,
    QTableWidget,
    QHeaderView,
    QAbstractItemView,
    QFileDialog,
    QLabel,
)
from PySide6.QtCore import Qt
from engine import local_path, path_parts, safe
from file_context import bounded_read
from profiles import names, thumbnail
from timeline import label

IDS = (
    "rainbow-dash",
    "twilight-sparkle",
    "rarity",
    "fluttershy",
    "pinkie-pie",
    "applejack",
    "sunset-shimmer",
    "starlight-glimmer",
    "princess-celestia",
    "princess-luna",
    "princess-cadance",
)
SUFFIXES = {".png", ".jpeg", ".jpg", ".webp"}
MB = 1024 * 1024


def match(filename, team):
    def normalize(s):
        return re.sub(r"[ _.-]+", "", s.casefold())

    stem = Path(filename).stem
    key = normalize(re.sub(r"^\d{1,2}[ _.-]+", "", stem))
    for i, slug in enumerate(IDS):
        variants = [
            slug,
            names[i],
            team[i][0],
            slug.removeprefix("princess-"),
            team[i][0].removeprefix("Принцесса "),
        ]
        if i == 1:
            variants.append("Твайлайт Спаркл")
        if i == 10:
            variants.extend(("cadence", "princess-cadence"))
        if key in map(normalize, variants):
            return i
    return None


def zip_images(path):
    data = bounded_read(path.parent, path.name, 48 * MB)
    # Bound the central directory before ZipFile constructs per-entry objects.
    end = data.rfind(b"PK\x05\x06", max(0, len(data) - 65557))
    if end < 0 or len(data) - end < 22:
        raise ValueError()
    disk, start, n, count, size, offset, comment = struct.unpack_from(
        "<4H2IH", data, end + 4
    )
    if (
        disk
        or start
        or n != count
        or count > 64
        or size > 65536
        or offset + size != end
        or end + 22 + comment != len(data)
        or data[end - 20 : end - 16] == b"PK\x06\x07"
    ):
        raise ValueError()
    total = 0
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        if len(z.infolist()) != count:
            raise ValueError()
        for entry in z.infolist():
            name = entry.orig_filename
            if len(name) > 240 or "\\" in name or name != entry.filename:
                raise ValueError()
            tuple(path_parts(name.removesuffix("/")))
            mode = stat.S_IFMT(entry.external_attr >> 16)
            total += entry.file_size
            if (
                mode not in (0, stat.S_IFREG, stat.S_IFDIR)
                or entry.flag_bits & 1
                or entry.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED)
                or total > 48 * MB
                or entry.file_size > 8 * MB
            ):
                raise ValueError()
            if entry.is_dir() or Path(name).suffix.lower() not in SUFFIXES:
                continue
            if mode == stat.S_IFDIR:
                raise ValueError()
            with z.open(entry) as f:
                raw = f.read(8 * MB + 1)
                if len(raw) != entry.file_size:
                    raise ValueError()
                yield name, raw


def folder_images(path):
    for index, item in enumerate(path.iterdir()):
        if index >= 64:
            raise ValueError()
        if item.suffix.lower() in SUFFIXES:
            yield item.name, bounded_read(path, item.name, 8 * MB)


def preview(path):
    path = local_path(Path(path))
    rows = []
    total = 0
    for name, raw in folder_images(path) if path.is_dir() else zip_images(path):
        total += len(raw)
        if len(rows) >= 22 or total > 48 * MB:
            raise ValueError()
        rows.append((name, thumbnail(raw)))
    if not rows:
        raise ValueError()
    return sorted(rows, key=lambda row: row[0].casefold())


def install(home, changes):
    if not changes:
        return
    root = local_path(home)
    targets = {}
    temp = Path(tempfile.mkdtemp(dir=root, prefix=".portraits-"))
    keep = False
    try:
        for i, pix in changes.items():
            if type(i) != int or not 0 <= i < len(IDS):
                raise ValueError()
            target = safe(root, f"{i}.png")
            if target.exists() and not target.is_file():
                raise ValueError()
            staged = Path(temp) / target.name
            if pix is not None and not pix.save(str(staged), "PNG"):
                raise OSError()
            targets[target] = staged
        # Keep backups until the full batch is installed. Never derive destination
        # names from the input archive. Preserve backups if rollback itself fails.
        saved = {}
        try:
            for target, staged in targets.items():
                safe(root, target.name)
                old = temp / (target.name + ".old")
                if target.exists():
                    old.write_bytes(bounded_read(root, target.name, 8 * MB))
                if staged.exists():
                    os.replace(staged, target)
                else:
                    target.unlink(missing_ok=True)
                saved[target] = old
        except (OSError, ValueError):
            for target, old in reversed(saved.items()):
                try:
                    if old.exists():
                        os.replace(old, target)
                    else:
                        target.unlink(missing_ok=True)
                except OSError:
                    keep = True
            raise
    finally:
        if not keep:
            for child in temp.iterdir():
                child.unlink()
            temp.rmdir()


class Portraits(QDialog):
    def __init__(self, parent, w):
        super().__init__(parent)
        self.w = w
        self.t = t = w.t
        self.setWindowTitle(t("Портреты команды", "Team portraits"))
        self.resize(min(820, w.width() - 28), min(790, w.height() - 45))
        outer = QVBoxLayout(self)
        top = QHBoxLayout()
        outer.addLayout(top)
        self.folder = QPushButton(t("Выбрать папку…", "Choose folder…"))
        self.archive = QPushButton(t("Открыть ZIP…", "Open ZIP…"))
        for b in (self.folder, self.archive):
            top.addWidget(b)
            b.setAutoDefault(False)
        self.folder.clicked.connect(lambda: self.choose(False))
        self.archive.clicked.connect(lambda: self.choose(True))
        outer.addWidget(
            label(
                t(
                    "До 22 изображений · PNG, WebP, JPEG · 8 МиБ каждое. Проверьте назначения. Замена произойдёт после сохранения настроек.",
                    "Up to 22 images · PNG, WebP, JPEG · 8 MiB each. Check assignments. Replacements apply when settings are saved.",
                )
            )
        )
        self.table = QTableWidget(0, 3)
        self.table.setHorizontalHeaderLabels(
            [t("Вид", "Preview"), t("Файл", "File"), t("Профиль", "Profile")]
        )
        self.table.setSelectionMode(QAbstractItemView.NoSelection)
        self.table.verticalHeader().hide()
        self.table.verticalHeader().setDefaultSectionSize(49)
        self.table.setColumnWidth(0, 74)
        self.table.horizontalHeader().setSectionResizeMode(1, QHeaderView.Stretch)
        self.table.setColumnWidth(2, 248)
        outer.addWidget(self.table)
        self.note = label("")
        outer.addWidget(self.note)
        bottom = QHBoxLayout()
        outer.addLayout(bottom)
        cancel = QPushButton(t("Отмена", "Cancel"))
        self.confirm = QPushButton(t("Подтвердить выбор", "Confirm selection"))
        cancel.setDefault(True)
        self.confirm.setAutoDefault(False)
        self.confirm.setEnabled(False)
        cancel.clicked.connect(self.reject)
        self.confirm.clicked.connect(self.accept)
        bottom.addWidget(cancel)
        bottom.addWidget(self.confirm)
        self.rows = []
        self.boxes = []
        self.note.setText(
            t(
                "Имена файлов совпадают с именами профилей или ID, например rainbow-dash.png. Можно назначить вручную.",
                "Use profile names or IDs such as rainbow-dash.png. Manual assignment is available.",
            )
        )

    def choose(self, archive):
        path = (
            QFileDialog.getOpenFileName(self, self.windowTitle(), "", "ZIP (*.zip)")[0]
            if archive
            else QFileDialog.getExistingDirectory(self, self.windowTitle())
        )
        if path:
            self.load(path)

    def load(self, path):
        self.confirm.setEnabled(False)
        self.table.setRowCount(0)
        self.rows = []
        self.boxes = []
        t = self.t
        try:
            self.rows = preview(path)
        except Exception:
            self.note.setText(
                t(
                    "Проверьте формат, имена, ссылки и лимиты пакета. Ничего не выбрано.",
                    "Check format, filenames, links and package limits. Nothing selected.",
                )
            )
            return
        self.table.setRowCount(len(self.rows))
        for index, (name, pix) in enumerate(self.rows):
            icon = QLabel()
            icon.setAlignment(Qt.AlignCenter)
            icon.setPixmap(
                pix.scaled(39, 39, Qt.KeepAspectRatio, Qt.SmoothTransformation)
            )
            self.table.setCellWidget(index, 0, icon)
            text = label(name)
            text.setToolTip(name)
            self.table.setCellWidget(index, 1, text)
            choice = QComboBox()
            choice.setAccessibleName(name)
            choice.addItem(t("Пропустить", "Skip"), None)
            for i in range(len(IDS)):
                choice.addItem(self.w.profile(i)[0], i)
            target = match(name, self.w.cfg["team"])
            choice.setCurrentIndex(0 if target is None else target + 1)
            self.table.setCellWidget(index, 2, choice)
            self.boxes.append(choice)
            choice.currentIndexChanged.connect(self.validate)
        self.validate()

    def selected(self):
        return {
            box.currentData(): row[1]
            for box, row in zip(self.boxes, self.rows)
            if box.currentData() is not None
        }

    def validate(self):
        count = len(self.selected())
        duplicate = count != sum(box.currentData() is not None for box in self.boxes)
        self.confirm.setEnabled(count > 0 and not duplicate)
        self.note.setText(
            self.t(
                "Один профиль выбран дважды. Исправьте выбор.",
                "Duplicate profile. Adjust assignments.",
            )
            if duplicate
            else self.t("Назначено ", "Assigned ")
            + str(count)
            + self.t("   ·   пропущено ", "   ·   skipped ")
            + str(len(self.rows) - count)
        )
