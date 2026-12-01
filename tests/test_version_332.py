"""3.3.2 (bump như 3.3.1): PackageContents.xml + ClaudePalette.csproj cùng phiên bản; ProductCode MỚI, UpgradeCode giữ. python -I -B tests\\test_version_332.py"""
import os, re, sys
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
pc = open(os.path.join(root, "PackageContents.xml"), encoding="utf-8-sig").read()
cp = open(os.path.join(root, "installer", "ClaudePalette.csproj"), encoding="utf-8-sig").read()
fail = cases = 0


def check(label, ok):
    global fail, cases
    cases += 1
    if not ok:
        fail += 1
        print("FAIL", label)


V = "3.3.2"
m = re.search(r'AppVersion="([^"]+)"', pc)
check("AppVersion = " + V, m is not None and m.group(1) == V)
ce = re.findall(r'<ComponentEntry\b[^>]*\bVersion="([^"]+)"', pc)
check("đúng 3 ComponentEntry (net46 / net8 / net10), Version = AppVersion (pack_setup tự đòi)", len(ce) == 3 and all(v == V for v in ce))
check("csproj Version / AssemblyVersion / FileVersion = 3.3.2 / 3.3.2.0 / 3.3.2.0",
      "<Version>3.3.2</Version>" in cp and "<AssemblyVersion>3.3.2.0</AssemblyVersion>" in cp and "<FileVersion>3.3.2.0</FileVersion>" in cp)
pcode = re.search(r'ProductCode="(\{[0-9A-Fa-f-]{36}\})"', pc)
OLD = ("{4F1FE8CB-063F-4777-90EB-FBBE5CADB2EA}", "{BD5D37B0-C5EA-4D9B-BB3A-0D0AE17D886C}")  # ProductCode của 3.3.1 / 3.3.0
check("ProductCode là GUID MỚI {85977CB2-2195-4F25-BF6D-27E312F029BD}", pcode is not None and pcode.group(1).upper() == "{85977CB2-2195-4F25-BF6D-27E312F029BD}")
check("ProductCode khác ProductCode của 3.3.1 và 3.3.0", pcode is not None and pcode.group(1).upper() not in OLD)
check("UpgradeCode giữ nguyên {2D9A6B13-7E45-4F80-B1C3-5E8D2A4F6C70}", 'UpgradeCode="{2D9A6B13-7E45-4F80-B1C3-5E8D2A4F6C70}"' in pc)
print(f"{cases - fail}/{cases} PASS")
sys.exit(fail)
