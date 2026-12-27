"""Local session metadata. Tool arguments and results never enter this log."""

import json, os, tempfile
from pathlib import Path

PHASES = {
    "skipped": ("Пропущено после ошибки", "Skipped after failure"),
    "conflict": ("Конфликт файла", "File conflict"),
    "pending": ("Исход неизвестен", "Outcome unknown"),
    "waiting": ("Ожидалось подтверждение", "Awaiting approval"),
    "approved": ("Разрешено, результат неизвестен", "Approved, outcome unknown"),
    "rejected": ("Отклонено", "Declined"),
    "ok": ("Завершено", "Completed"),
    "failed": ("Ошибка", "Failed"),
    "interrupted": ("Прервано", "Interrupted"),
}


def save(path, rows):
    with tempfile.NamedTemporaryFile(
        dir=path.parent, mode="w", encoding="utf8", delete=False
    ) as f:
        tmp = Path(f.name)
        try:
            json.dump(rows, f, ensure_ascii=False)
            f.flush()
            os.fsync(f.fileno())
        except BaseException:
            f.close()
            tmp.unlink(missing_ok=True)
            raise
    try:
        tmp.replace(path)
    finally:
        tmp.unlink(missing_ok=True)


def load(path):
    rows = json.loads(path.read_text("utf8"))
    if not isinstance(rows, list):
        raise ValueError()
    for row in rows:
        if (
            not isinstance(row, dict)
            or row.get("role") not in ("user", "assistant")
            or not all(isinstance(row.get(k), str) for k in ("name", "content"))
        ):
            raise ValueError()
        if not isinstance(row.get("stats", []), list) or not isinstance(
            row.get("operations", []), list
        ):
            raise ValueError()
        for stat in row.get("stats", []):
            if (
                not isinstance(stat, dict)
                or not isinstance(stat.get("counts"), list)
                or len(stat["counts"]) != 5
                or not all(type(v) is int for v in stat["counts"])
                or not isinstance(stat.get("name"), str)
                or not isinstance(stat.get("model"), str)
                or type(stat.get("stage")) is not int
                or stat["stage"] not in range(4)
            ):
                raise ValueError()
        for op in row.get("operations", []):
            if (
                not isinstance(op, dict)
                or not isinstance(op.get("kind"), str)
                or not isinstance(op.get("phase"), str)
                or op["phase"] not in PHASES
            ):
                raise ValueError()
    return rows


def summary(row, en):
    lines = []
    if row.get("incomplete"):
        outcome = row.get("outcome")
        lines.append(
            outcome
            if isinstance(outcome, str)
            else (
                "Interrupted session · check files before continuing"
                if en
                else "Сессия прервана · проверьте файлы перед продолжением"
            )
        )
    for i, op in enumerate(row.get("operations", []), 1):
        phase = PHASES[op["phase"]][int(en)]
        code = f" · exit {op['exit']}" if type(op.get("exit")) is int else ""
        if op.get("approved") and op["phase"] != "approved":
            phase = ("Approved → " if en else "Разрешено → ") + phase
        lines.append(f"{i:02}   {op['kind']}   ·   {phase}{code}")
    return lines
