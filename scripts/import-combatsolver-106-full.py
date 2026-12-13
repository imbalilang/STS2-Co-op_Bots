"""Vendor CombatSolver v1.1.1 under the existing CoopBots.CombatSolver106 assembly identity.

Migration stage 3. Stage 1/2 vendored only the HotKernel simulation core into
CoopBots.Kernel/Vendor106 with namespace isolation, because the engine had to
coexist with the 0.41 Vendor inside one assembly. This stage vendors the whole
upstream library into its own assembly, keeping upstream namespaces and
embedded resource names intact, so CoopBots can drive upstream's own search
(HotSearchCoordinator.Solve) instead of reimplementing it.

Differences from a plain checkout:
  * Runtime/Entry.cs loses its [ModInitializer] attribute. This assembly is a
    dependency library, never an independently loaded mod; its initializer must
    not run inside CoopBots (it would install the CombatSolver runtime patches).
  * A generated AssemblyInfo grants InternalsVisibleTo CoopBots.Kernel and
    PatchSmoke, because every upstream entry point is internal.

Pinned to tag v1.1.1 / commit 4b70ef5. Deterministic output (sorted files, LF)
with per-file SHA-256 in COMBATSOLVER106_SOURCES.json.

Usage:
    python scripts/import-combatsolver-106-full.py
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
from pathlib import Path

UPSTREAM_REPO = "https://github.com/Torch1230/CombatSolver"
UPSTREAM_TAG = "v1.1.1"
UPSTREAM_COMMIT = "4b70ef5ff87470330bbbf91f0f97975ac019c5eb"
UPSTREAM_LICENSE = "MIT"
MANIFEST = "COMBATSOLVER106_SOURCES.json"
FRIENDS = ("CoopBots.Kernel", "PatchSmoke")

ENTRY_ATTRIBUTE = "[ModInitializer(nameof(Initialize))]\n"
ENTRY_REPLACEMENT = (
    "// [ModInitializer] removed by CoopBots importer (scripts/import-combatsolver-106-full.py):\n"
    "// this assembly is a dependency library, not a loaded mod, and must not run the\n"
    "// CombatSolver runtime initializer inside CoopBots.\n"
)

# Per-seat capture, same intent as the stage-1/2 patch set, extended to the
# full library because CoopBots solves every seat, including remote bots.
# Upstream captures LocalContext.GetMe and assumes combat.Players.Single().
PATCHES = {
    "src/HotKernel/Import/HotRootBuilder.cs": [
        ("public static HotRootBundle BuildFromLive(CombatState state)",
         "public static HotRootBundle BuildFromLive(CombatState state, Player? selectedPlayer = null)", 1),
        ('Player player = LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("找不到本地玩家。");',
         'Player player = selectedPlayer ?? LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("找不到本地玩家。");', 1),
        ("int madScienceUpgradeCapacity = MadScienceGrowth.CaptureRemainingCapacity(state);",
         "int madScienceUpgradeCapacity = MadScienceGrowth.CaptureRemainingCapacity(state, player);", 1),
    ],
    "src/Search/GrowthPolicy.cs": [
        ("public static int CaptureRemainingCapacity(CombatState combat)",
         "public static int CaptureRemainingCapacity(CombatState combat, MegaCrit.Sts2.Core.Entities.Players.Player selectedPlayer)", 1),
        ("var player = combat.Players.Single();",
         "var player = selectedPlayer;", 1),
    ],
    "src/Search/GrowthOpportunityPolicy.cs": [
        ("public static GrowthOpportunityTargets Capture(CombatState state)",
         "public static GrowthOpportunityTargets Capture(CombatState state, MegaCrit.Sts2.Core.Entities.Players.Player selectedPlayer)", 1),
        ("int madScienceUpgradeCapacity = MadScienceGrowth.CaptureRemainingCapacity(state);",
         "int madScienceUpgradeCapacity = MadScienceGrowth.CaptureRemainingCapacity(state, selectedPlayer);", 1),
    ],
    "src/Runtime/CombatRootSnapshot.cs": [
        ("public static CapturedHotRoot CaptureHotRoot(CombatState state)",
         "public static CapturedHotRoot CaptureHotRoot(CombatState state, Player? selectedPlayer = null)", 1),
        ("PotionHpThresholds? potionThresholds = null,\n        CapturedHotRoot? prebuiltRoot = null)",
         "PotionHpThresholds? potionThresholds = null,\n        CapturedHotRoot? prebuiltRoot = null,\n        Player? selectedPlayer = null)", 1),
        ("HotRootBuilder.BuildFromLive(state)",
         "HotRootBuilder.BuildFromLive(state, selectedPlayer)", 2),
        ('Player player = LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("找不到本地玩家。");',
         'Player player = selectedPlayer ?? LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("找不到本地玩家。");', 1),
    ],
    "src/Runtime/SolverDisplayNames.cs": [
        ("public static SolverDisplayNames Capture(CombatState state)",
         "public static SolverDisplayNames Capture(CombatState state, Player? selectedPlayer = null)", 1),
        ('Player player = LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("找不到本地玩家。");',
         'Player player = selectedPlayer ?? LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("找不到本地玩家。");', 1),
    ],
    # Per-seat policy capture: both helpers used to read LocalContext.GetMe.
    "src/Runtime/SolverController.cs": [
        ("        SolverTheftPolicy? theftPolicy,\n        SearchInteractionState? interaction = null)",
         "        SolverTheftPolicy? theftPolicy,\n        SearchInteractionState? interaction = null,\n        Player? selectedPlayer = null)", 1),
        ("        SolverPotionPolicy defaultPolicy,\n        PotionHpThresholds? thresholds = null)",
         "        SolverPotionPolicy defaultPolicy,\n        PotionHpThresholds? thresholds = null,\n        Player? selectedPlayer = null)", 1),
        ('        AssertMainThread();\n'
         '        Player player = LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("当前战斗找不到本地玩家。");\n'
         '        List<PotionSlotDirective> directives = [];',
         '        AssertMainThread();\n'
         '        Player player = selectedPlayer ?? LocalContext.GetMe(state)\n'
         '            ?? throw new InvalidOperationException("当前战斗找不到本地玩家。");\n'
         '        List<PotionSlotDirective> directives = [];', 1),
        ("CapturePotionStrategy(state, settings.PotionPolicy, settings.PotionThresholds),",
         "CapturePotionStrategy(state, settings.PotionPolicy, settings.PotionThresholds, selectedPlayer),", 1),
        ("GrowthOpportunityTargets = GrowthOpportunityPolicy.Capture(state),",
         "GrowthOpportunityTargets = GrowthOpportunityPolicy.Capture(state, selectedPlayer ?? MegaCrit.Sts2.Core.Context.LocalContext.GetMe(state)!),", 1),
    ],
}
PATCH_NOTES = {
    "src/HotKernel/Import/HotRootBuilder.cs": "per-seat capture: BuildFromLive takes an explicit player",
    "src/Search/GrowthPolicy.cs": "per-seat capture: MadScience growth capacity reads the captured seat",
    "src/Search/GrowthOpportunityPolicy.cs": "per-seat capture: growth opportunity capture takes the captured seat",
    "src/Runtime/CombatRootSnapshot.cs": "per-seat capture: root snapshot takes an explicit player",
    "src/Runtime/SolverDisplayNames.cs": "per-seat display names for the captured seat",
    "src/Runtime/SolverController.cs": "local-player call site adjusted for the per-seat growth signature",
}

ASSEMBLY_INFO = """\
// Generated by scripts/import-combatsolver-106-full.py.
using System.Runtime.CompilerServices;
""" + "".join(
    f'[assembly: InternalsVisibleTo("{friend}")]\n' for friend in FRIENDS
)


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def fail(message: str) -> None:
    print("import-combatsolver-106-full: " + message, file=sys.stderr)
    raise SystemExit(1)


def verify_checkout(source: Path) -> None:
    git = shutil.which("git")
    if git is None:
        fail("git is required to verify the pinned source checkout")
    try:
        head = subprocess.run(
            [git, "-C", str(source), "rev-parse", "HEAD"],
            check=True, capture_output=True, text=True,
        ).stdout.strip()
        changes = subprocess.run(
            [git, "-C", str(source), "status", "--porcelain", "--untracked-files=all", "--", "src", "LICENSE"],
            check=True, capture_output=True, text=True,
        ).stdout.strip()
    except (subprocess.CalledProcessError, OSError) as error:
        fail(f"cannot read git HEAD of {source}: {error}")
    if head != UPSTREAM_COMMIT:
        fail(f"source HEAD is {head}, expected {UPSTREAM_COMMIT} ({UPSTREAM_TAG})")
    if changes:
        fail("source checkout has local changes under src or LICENSE")


def main() -> None:
    root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=root / f"work/combatsolver-sync-{UPSTREAM_TAG}")
    parser.add_argument("--output", type=Path, default=root / "src/CoopBots.CombatSolver106/Sources")
    args = parser.parse_args()

    source = args.source.resolve()
    output = args.output.resolve()
    verify_checkout(source)

    if output.exists():
        if output == root or root not in output.parents:
            fail(f"refusing to replace output outside the repository: {output}")
        if any(output.iterdir()) and not (output / MANIFEST).is_file():
            fail(f"refusing to replace {output}: it is not a previous full import")
        shutil.rmtree(output)
    output.mkdir(parents=True)

    files = sorted((source / "src").rglob("*.cs"))
    if not files:
        fail("no sources under src/; is --source a CombatSolver checkout?")
    # SolverText resolves this by the embedded logical name, so the resource is
    # vendored alongside the code it belongs to.
    resource = source / "src/UI/English.json"
    if not resource.is_file():
        fail("missing src/UI/English.json")
    records = []
    patched = []
    for path in files:
        relative = path.relative_to(source).as_posix()
        raw = path.read_bytes()
        text = raw.decode("utf-8-sig").replace("\r\n", "\n")
        if relative == "src/Runtime/Entry.cs":
            count = text.count(ENTRY_ATTRIBUTE)
            if count != 1:
                fail(f"Entry.cs initializer anchor expected 1, found {count}")
            text = text.replace(ENTRY_ATTRIBUTE, ENTRY_REPLACEMENT)
            patched.append(relative)
        for old, new, expected in PATCHES.get(relative, []):
            count = text.count(old)
            if count != expected:
                fail(
                    f"{relative}: anchor expected {expected} occurrence(s), found {count}: "
                    + repr(old.splitlines()[0])
                )
            text = text.replace(old, new)
        if relative in PATCH_NOTES:
            patched.append(relative)
        target = output / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        records.append({
            "path": relative,
            "source_sha256": sha256(raw),
            "staged_sha256": sha256(text.encode("utf-8")),
        })

    resource_relative = "src/UI/English.json"
    resource_raw = resource.read_bytes()
    resource_target = output / resource_relative
    resource_target.parent.mkdir(parents=True, exist_ok=True)
    resource_target.write_bytes(resource_raw)
    records.append({
        "path": resource_relative,
        "source_sha256": sha256(resource_raw),
        "staged_sha256": sha256(resource_raw),
    })

    generated = output / "Generated/AssemblyInfo.cs"
    generated.parent.mkdir(parents=True, exist_ok=True)
    generated.write_text(ASSEMBLY_INFO, encoding="utf-8", newline="\n")

    manifest = {
        "repo": UPSTREAM_REPO,
        "tag": UPSTREAM_TAG,
        "commit": UPSTREAM_COMMIT,
        "license": UPSTREAM_LICENSE,
        "namespaces": "unchanged (assembly-isolated)",
        "generated_files": ["Generated/AssemblyInfo.cs"],
        "patches": [
            {
                "path": "src/Runtime/Entry.cs",
                "description": "remove [ModInitializer]; dependency library must not self-initialize",
            },
        ] + [
            {"path": path, "description": note} for path, note in PATCH_NOTES.items()
        ],
        "friends": list(FRIENDS),
        "files": records,
    }
    (output / MANIFEST).write_text(
        json.dumps(manifest, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8", newline="\n",
    )
    print(f"import-combatsolver-106-full: {len(records)} files -> {output}")
    print(f"  pinned {UPSTREAM_TAG} {UPSTREAM_COMMIT}; patched {patched}")


if __name__ == "__main__":
    main()
