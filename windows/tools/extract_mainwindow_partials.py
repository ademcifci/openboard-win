#!/usr/bin/env python3
from __future__ import annotations

from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "OpenBoard.Win"
SOURCE = ROOT / "MainWindow.xaml.cs"

HEADER = """using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
"""

SPECS: dict[str, list[tuple[int, int]]] = {
    "SelfTest": [(1796, 2688)],
    "Dialogs": [(2690, 3470)],
    "Tasks": [(3472, 3592)],
    "Sidebar": [(952, 1029), (1263, 1711)],
    "Store": [(340, 387), (661, 703), (756, 920)],
    "Inspector": [(428, 475), (579, 659)],
    "Layout": [(388, 427), (516, 578), (727, 755)],
    "Navigation": [(704, 725), (1030, 1124), (1243, 1262), (1713, 1794)],
    "Accelerators": [(937, 950)],
    "Chrome": [(43, 97), (1126, 1194), (3594, 3668)],
}


def main() -> None:
    lines = SOURCE.read_text(encoding="utf-8").splitlines(keepends=True)
    remove: set[int] = set()
    for name, ranges in SPECS.items():
        chunks: list[str] = []
        for start, end in ranges:
            for ln in range(start, end + 1):
                remove.add(ln)
            chunks.extend(lines[start - 1 : end])
        path = ROOT / f"MainWindow.{name}.cs"
        path.write_text(HEADER + "".join(chunks) + "}\n", encoding="utf-8")
        print(f"Wrote {path.name} ({len(chunks)} lines)")

    kept = [line for i, line in enumerate(lines, start=1) if i not in remove]
    SOURCE.write_text("".join(kept), encoding="utf-8")
    print(f"MainWindow.xaml.cs now {len(kept)} lines")


if __name__ == "__main__":
    main()