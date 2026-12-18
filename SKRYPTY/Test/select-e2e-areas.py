#!/usr/bin/env python3
"""SUS-92: picks UI E2E test areas from a git diff, using the path map in e2e-areas.json.

  select-e2e-areas.py [BASE]          diff BASE...HEAD (default origin/4.1.0); prints the dotnet test filter
  select-e2e-areas.py --files A B     same for an explicit list of changed paths
  select-e2e-areas.py --self-test

Output (stdout, one line): `ALL` (run everything), `NONE` (nothing that affects the app changed)
or a filter such as `Area=Catalog|Area=Install`. Reasons go to stderr.
Rules: a shared path or any path the map does not know -> ALL (safe default); docs and unit-test projects are skipped;
a changed UI E2E test selects the areas of its own [Trait("Area", ...)].
"""
import json, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
SKIP = ["**.md", "docs/**", "DOC/**", "LICENSE", ".gitignore", ".gitattributes", ".coderabbit.yaml",
        "SUSModder.Tests/**", "SUSModder.Core.Tests/**", "SUSModder.E2E.Tests/**",
        "SKRYPTY/Test/e2e-areas.json", "SKRYPTY/Test/select-e2e-areas.py"]
UI_TESTS = "SUSModder.UI.E2E.Tests/"


def expand(glob):
    m = re.search(r"\{([^{}]*)\}", glob)
    if not m:
        return [glob]
    return [g for part in m.group(1).split(",") for g in expand(glob[:m.start()] + part + glob[m.end():])]


def to_regex(glob):
    out = ""
    i = 0
    while i < len(glob):
        if glob.startswith("**", i):
            out += ".*"; i += 2
        elif glob[i] == "*":
            out += "[^/]*"; i += 1
        elif glob[i] == "?":
            out += "[^/]"; i += 1
        else:
            out += re.escape(glob[i]); i += 1
    return re.compile(out + r"\Z")


def compile_globs(globs):
    return [to_regex(g) for glob in globs for g in expand(glob)]


def matches(path, regexes):
    return any(r.match(path) for r in regexes)


def select(paths, area_map, read_file=lambda p: None):
    common = compile_globs(area_map["common"])
    areas = {name: compile_globs(globs) for name, globs in area_map["areas"].items()}
    skip = compile_globs(SKIP)
    chosen = set()
    for path in paths:
        if path.startswith(UI_TESTS):
            traits = re.findall(r'Trait\("Area",\s*"(\w+)"\)', read_file(path) or "")
            if not traits:
                return "ALL", f"{path}: UI E2E file without [Trait(\"Area\", ...)]"
            chosen.update(traits); continue
        if matches(path, skip):
            continue
        if matches(path, common):
            return "ALL", f"{path}: shared path"
        hit = [name for name, regexes in areas.items() if matches(path, regexes)]
        if not hit:
            return "ALL", f"{path}: not in e2e-areas.json"
        chosen.update(hit)
    if not chosen:
        return "NONE", "no app changes"
    return "|".join(f"Area={a}" for a in sorted(chosen)), ", ".join(sorted(chosen))


def self_test():
    m = {"common": ["SUSModder/App.axaml.cs", "SUSModder.Core/Utilities/{AppPaths,PathSettings}.cs"],
         "areas": {"Catalog": ["SUSModder/Views/{ModDetailDrawer,ModChangelog*}*", "SUSModder.Core/Api/Models/**"],
                   "Install": ["SUSModder/ViewModels/MainWindowViewModel.{ModOperations,BulkOperations}.cs"]}}
    assert select(["README.md", "SKRYPTY/Test/E2E-vm201.md", "SUSModder.Tests/X.cs"], m)[0] == "NONE"
    assert select(["SUSModder/Views/ModDetailDrawer.axaml"], m)[0] == "Area=Catalog"
    assert select(["SUSModder/Views/ModChangelogView.axaml.cs"], m)[0] == "Area=Catalog"
    assert select(["SUSModder.Core/Api/Models/Deep/Mod.cs"], m)[0] == "Area=Catalog"
    assert select(["SUSModder/ViewModels/MainWindowViewModel.BulkOperations.cs", "SUSModder/Views/ModDetailDrawer.axaml"], m)[0] \
        == "Area=Catalog|Area=Install"
    assert select(["SUSModder.Core/Utilities/PathSettings.cs"], m)[0] == "ALL"
    assert select(["SUSModder/Views/Unknown.axaml"], m)[0] == "ALL"
    assert select(["SUSModder/Views/ModDetailDrawerX/Inner.cs"], m)[0] == "ALL"  # '*' does not cross '/'
    ui = "SUSModder.UI.E2E.Tests/FirstRunTests.cs"
    assert select([ui], m, lambda p: '[Trait("Area", "FirstRun")]')[0] == "Area=FirstRun"
    assert select([ui], m, lambda p: "class AppSession")[0] == "ALL"
    # The real map must compile and route a known file.
    real = json.loads((HERE / "e2e-areas.json").read_text(encoding="utf-8"))
    assert select(["SUSModder/Views/LanguageSelectionDialog.axaml"], real)[0] == "Area=FirstRun"
    # Every glob must still match a tracked file, so renames do not silently drop files out of their area.
    tracked = subprocess.run(["git", "-C", str(HERE), "ls-files", "--full-name", ":/"], capture_output=True, text=True,
                             check=True).stdout.split()
    future = {"Directory.*", "global.json"}  # shared on purpose, before such files exist
    dead = [g for globs in [real["common"], *real["areas"].values()] for glob in globs for g in expand(glob)
            if g not in future and not any(to_regex(g).match(f) for f in tracked)]
    assert not dead, f"globs matching no file: {dead}"
    print("self-test ok")


def main(argv):
    if argv[:1] == ["--self-test"]:
        return self_test()
    root = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True, check=True).stdout.strip()
    if argv[:1] == ["--files"]:
        paths = argv[1:]
    else:
        base = argv[0] if argv else "origin/4.1.0"
        paths = subprocess.run(["git", "-C", root, "diff", "--name-only", f"{base}...HEAD"],
                               capture_output=True, text=True, check=True).stdout.split()
    area_map = json.loads((HERE / "e2e-areas.json").read_text(encoding="utf-8"))

    def read_file(p):
        f = Path(root) / p
        return f.read_text(encoding="utf-8", errors="replace") if f.exists() else None

    result, reason = select(paths, area_map, read_file)
    print(f"[select-e2e-areas] {len(paths)} changed file(s): {reason}", file=sys.stderr)
    print(result)


if __name__ == "__main__":
    main(sys.argv[1:])
