"""Looks into the packages before they go out: what has to be there is there, and nothing tells about the machine that built them.

    dotnet pack Skan.slnx -c Release -o folder
    python eng/check_packages.py folder

To be run on the machine that packed, from the same copy of the repository, because it looks for the folders of that machine. What it looks at comes from Git: a package made
from a copy without .git does not say its commit and is not good to go out.
"""
import json
import re
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
NETS = ("net10.0", "net11.0")
COMMON = {"README.md", "LICENSE", "NOTICE", "icon.png"}
TOOL = ("DotnetToolSettings.xml", "Skan.dll", "Skan.pdb", "Skan.xml", "Skan.Tool.dll", "Skan.Tool.pdb", "Skan.Tool.deps.json", "Skan.Tool.runtimeconfig.json")
WANTED = {
    "Skan": COMMON | {f"lib/{net}/Skan.{kind}" for net in NETS for kind in ("dll", "xml")},
    "Skan.DataIngestion": COMMON | {f"lib/{net}/Skan.DataIngestion.{kind}" for net in NETS for kind in ("dll", "xml")},
    "Skan.Extensions.AI": COMMON | {f"lib/{net}/Skan.Extensions.AI.{kind}" for net in NETS for kind in ("dll", "xml")},
    "Skan.Tool": COMMON | {".mcp/server.json"} | {f"tools/{net}/any/{file}" for net in NETS for file in TOOL},
}
# What each may depend on. Skan itself depends on nothing, and the tool carries what it needs.
DEPENDENCIES = {"Skan": set(), "Skan.DataIngestion": {"Skan", "Microsoft.Extensions.DataIngestion.Abstractions"}, "Skan.Extensions.AI": {"Skan", "Microsoft.Extensions.AI.Abstractions"}, "Skan.Tool": set()}
READMES = {"Skan": "README.md", "Skan.DataIngestion": "src/Skan.DataIngestion/README.md", "Skan.Extensions.AI": "src/Skan.Extensions.AI/README.md", "Skan.Tool": "src/Skan.Tool/README.md"}
SAME = {"LICENSE": "LICENSE", "NOTICE": "NOTICE", "icon.png": "src/Skan/icon.png", ".mcp/server.json": "src/Skan.Tool/.mcp/server.json"}
PREVIEWS = {"Skan.DataIngestion": "-preview.1"}  # what it adapts to is a preview, so it has to be one too
LARGEST = 3_500_000  # bytes; more means that something came in by mistake. The tool carries the library for two frameworks: 3.23 MB in 1.1


def lines(data):
    return data.replace(b"\r\n", b"\n").strip()


def check(folder, name):
    found = [one for one in folder.glob(f"{name}.*.nupkg") if re.fullmatch(re.escape(name) + r"\.\d.*\.nupkg", one.name)]
    if len(found) != 1:
        return [f"{name}: {len(found)} packages in the folder"], None
    problems = []
    with zipfile.ZipFile(found[0]) as package:
        files = {file for file in package.namelist() if not file.endswith((".nuspec", ".rels", ".psmdcp", "[Content_Types].xml"))}
        if files != WANTED[name]:
            problems.append(f"missing {sorted(WANTED[name] - files)}, not expected {sorted(files - WANTED[name])}")
        same = SAME | {"README.md": READMES[name]}
        problems += [f"{file} is not the one in the repository" for file in sorted(files & same.keys()) if lines(package.read(file)) != lines((ROOT / same[file]).read_bytes())]
        about = package.read(f"{name}.nuspec").decode("utf-8-sig")
        version = re.search(r"<version>(.*?)</version>", about)[1]
        problems += [f"does not name its {what}" for what, line in (("icon", "<icon>icon.png</icon>"), ("README", "<readme>README.md</readme>"), ("licence", '<license type="expression">Apache-2.0</license>')) if line not in about]
        commit = re.search(r'<repository type="git" url="https://github.com/[^"]+"[^>]* commit="([0-9a-f]{40})"', about)
        if not commit:
            problems.append("does not say which commit it was built from")
        groups = re.findall(r'<group targetFramework="([^"]+)"(?:\s*/>|>(.*?)</group>)', about, re.S)
        for net, group in groups:
            dependencies = dict(re.findall(r'<dependency id="([^"]+)" version="([^"]+)"', group))
            if dependencies.keys() != DEPENDENCIES[name]:
                problems.append(f"depends on {sorted(dependencies)} in {net}, and not on {sorted(DEPENDENCIES[name])}")
            if dependencies.get("Skan", version.removesuffix(PREVIEWS.get(name, ""))) != version.removesuffix(PREVIEWS.get(name, "")):
                problems.append(f"depends on Skan {dependencies['Skan']}, and is {version}")
        if not version.endswith(PREVIEWS.get(name, "")):
            problems.append(f"is {version}, and has to be a preview")
        if DEPENDENCIES[name] and len(groups) != len(NETS):
            problems.append(f"has dependencies for {len(groups)} versions of .NET, and not for {len(NETS)}")
        if name == "Skan.Tool":
            problems += tool(package, about, version)
        problems += folders(package)
    if found[0].stat().st_size > LARGEST:
        problems.append(f"takes {found[0].stat().st_size} bytes")
    symbols = found[0].with_suffix(".snupkg")
    if symbols.exists():
        with zipfile.ZipFile(symbols) as package:
            problems += folders(package)
    else:
        problems.append("has no symbols beside it")
    print(f"{found[0].name}: {found[0].stat().st_size:,} bytes")
    return [f"{name}: {problem}" for problem in problems], (version.removesuffix(PREVIEWS.get(name, "")), commit and commit[1])


def tool(package, about, version):
    """What makes it a command, and an MCP server that registries can list."""
    problems = [f"is not of the type {kind}" for kind in ("DotnetTool", "McpServer") if f'<packageType name="{kind}"' not in about]
    entry = json.loads(package.read(".mcp/server.json"))
    if {entry["version"], *(one["version"] for one in entry["packages"])} != {version}:
        problems.append(".mcp/server.json has another version")
    if f"mcp-name: {entry['name']} " not in package.read("README.md").decode():
        problems.append("the README does not have the mcp-name of .mcp/server.json, by which the registry knows its owner")
    problems += [f"the command is not skan in {net}" for net in NETS if b'<Command Name="skan"' not in package.read(f"tools/{net}/any/DotnetToolSettings.xml")]
    return problems


def folders(package):
    """Folders of the machine that a program or its symbols name. Those of a build that hides them start with /_/."""
    mine = [part.encode(code).lower() for part in (str(ROOT), ROOT.as_posix(), str(Path.home()), Path.home().as_posix()) for code in ("utf-8", "utf-16-le")]
    return [f"{file} names a folder of this machine" for file in package.namelist() if file.endswith((".dll", ".pdb", ".json", ".xml")) and any(one in package.read(file).lower() for one in mine)]


def main():
    results = [check(Path(sys.argv[1]), name) for name in WANTED]
    problems = [problem for found, _ in results for problem in found]
    if len({about for _, about in results}) > 1:
        problems.append(f"the packages were not built together: {[about for _, about in results]}")
    print("\n".join(problems) or f"fine: {results[0][1][0]} from {results[0][1][1]}")
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
