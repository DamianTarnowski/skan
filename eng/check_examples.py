"""Compiles every C# example of the READMEs and of the skill for agents against the packages, because people and language models copy them as they stand.

    dotnet pack Skan.slnx -c Release -o folder
    python eng/check_examples.py folder

The examples become methods of one class in a program outside the repository, for .NET 10 with its own C#. What an example takes for granted, such as "document" or "your program", stands in GIVEN.
"""
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PLACES = ("README.md", "skills/skan/SKILL.md", "src/Skan.DataIngestion/README.md", "src/Skan.Extensions.AI/README.md")
GIVEN = """
    static Document document = null!, contract = null!, annex = null!;
    static byte[] bytes = [];
    static Task<Document> Read(string path) => throw new NotSupportedException();
    static Task<List<OcrPage>> MyOcr(ReadOnlyMemory<byte> pdf) => throw new NotSupportedException();
    static IChatClient GetYourClient() => throw new NotSupportedException();
    record OcrPage(int Number, double PixelWidth, double PixelHeight, string? Text, List<OcrWord> Words);
    record OcrWord(string Text, double Left, double Top, double Right, double Bottom, double Confidence);
"""


def examples():
    for place in PLACES:
        text = (ROOT / place).read_text(encoding="utf-8")
        for found in re.finditer(r"^```csharp\n(.*?)^```", text, re.S | re.M):
            yield place, text.count("\n", 0, found.start()) + 2, found[1]


def main(folder):
    packages = {found[1]: found[2] for file in Path(folder).glob("Skan*.nupkg") if (found := re.fullmatch(r"(Skan[A-Za-z.]*)\.(\d.*)\.nupkg", file.name))}
    if missing := {"Skan", "Skan.DataIngestion", "Skan.Extensions.AI"} - packages.keys():
        return print(f"not in the folder: {sorted(missing)}") or 1
    usings, methods = {"using Skan;", "using Skan.DataIngestion;", "using Skan.Extensions.AI;", "using Microsoft.Extensions.AI;", "using Microsoft.Extensions.DataIngestion;"}, []
    for number, (place, line, code) in enumerate(examples()):
        usings |= set(re.findall(r"^using [\w.]+;$", code, re.M))
        code = re.sub(r"^using [\w.]+;$", "", code, flags=re.M).rstrip()
        # An example may be one expression, to be put into the code around it.
        end = "" if code.endswith((";", "}")) or "//" in code.rsplit("\n", 1)[-1] else ";"
        methods.append(f'    static async Task Example{number}()\n    {{\n#line {line} "{place}"\n{code}{end}\n#line default\n    }}\n')
    with tempfile.TemporaryDirectory() as place:
        at = Path(place)
        (at / "Examples.cs").write_text("\n".join(sorted(usings)) + "\n\nstatic class Examples\n{" + GIVEN + "\n" + "\n".join(methods) + "\n    static void Main() { }\n}\n", encoding="utf-8")
        (at / "Examples.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><LangVersion>14</LangVersion><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings>
    <RestorePackagesPath>{at / 'packages'}</RestorePackagesPath><NoWarn>CS1998;CS8321;CS0219;CS0168;CS8632</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    {"".join(f'<PackageReference Include="{name}" Version="[{packages[name]}]" />' for name in ("Skan", "Skan.DataIngestion", "Skan.Extensions.AI"))}
    <PackageReference Include="Microsoft.Extensions.AI" Version="*" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
        (at / "nuget.config").write_text(f"""<configuration><packageSources><clear /><add key="built" value="{Path(folder).resolve()}" /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>""", encoding="utf-8")
        done = subprocess.run(["dotnet", "build", "-v", "q", "--nologo", "-nodeReuse:false"], cwd=at, capture_output=True, text=True, encoding="utf-8", errors="replace")
        problems = sorted({re.sub(r" \[[^\]]*\]$", "", line.strip()).replace(str(at) + "\\", "").replace(str(at) + "/", "") for line in done.stdout.splitlines() if re.search(r"(error|warning) [A-Z]+\d+", line)})
    print("\n".join(problems) if problems else f"{len(methods)} examples compile" if done.returncode == 0 else done.stdout)
    return 1 if problems or done.returncode else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]) if len(sys.argv) == 2 else __doc__)
