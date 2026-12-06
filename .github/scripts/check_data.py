"""MonsterDex data-tc 推送前檢查（CI 與本機共用）。用法：python .github/scripts/check_data.py [資料根目錄]

檢查插件解析時會整檔失敗、或靜默取錯的形狀：YAML 可解析且同檔無重複鍵；怪物鍵是「列號-名稱」、
列號放得進 uint32、跨檔不重複（KNOWN_DUP_IDS 除外）；欄位與列舉名插件都認得；樓層／地圖／語言檔的形狀；
locales.json 既有語言順序不變（設定檔存的是第幾個語言）。
列號在台服 BNpcName 有沒有名字要 EXD，CI 不跑，改在本機推送前跑。離開碼：0 全過／1 有錯
"""
import json
import os
import re
import sys

import yaml

# 插件 Storage/MobData.cs 的列舉；改那邊時這裡一起改。
WEAKNESS = {"None", "Stun", "Heavy", "Slow", "Sleep", "Bind", "Undead",
            "StunUnknown", "HeavyUnknown", "SlowUnknown", "SleepUnknown", "BindUnknown", "UndeadUnknown",
            "All", "AllUnknown"}
AGGRO = {"Undefined", "Sight", "Sound", "Proximity", "Boss", "Bloodlust", "Magic"}
THREAT = {"Undefined", "Easy", "Caution", "Dangerous", "Vicious"}
CONTENT_TYPE = {"None", "Raid", "Dungeon", "GuildOrder", "Trial", "CrystallineConflict", "Frontlines",
                "QuestBattle", "BeginnerTraining", "DeepDungeon", "TreasureHuntDungeon", "SeasonalDungeon",
                "RivalWing", "MaskedCarnivale", "Mahjong", "GoldSaucer", "OceanFishing", "UnrealTrial",
                "TripleTriad", "VariantDungeon", "CriterionDungeon", "BondingCeremony", "PublicTripleTriad",
                "Eureka", "CalamityRetold", "LeapOfFaith", "Diadem", "Bozja", "Delubrum", "IslandSanctuary",
                "FallGuys"}
ELEMENTAL_CHANGE_TIME = {"None", "Night", "Day", "Both"}
FLAG_FIELDS = {"Weakness": WEAKNESS, "InstanceContentType": CONTENT_TYPE}
SCALAR_FIELDS = {"Aggro": AGGRO, "Threat": THREAT}
BOOL_FIELDS = {"IsMutation", "IsAaptation"}
# ElementalType 在插件裡是空列舉：任何值都會解析失敗。
KNOWN_FIELDS = set(FLAG_FIELDS) | set(SCALAR_FIELDS) | BOOL_FIELDS | {"ElementalChangeTimes"}

# 已知的跨檔重複列號：留哪一筆是遊戲機制事實，確認前不動。
KNOWN_DUP_IDS = {5298}
# 設定檔的 Locale 存索引：既有語言只能在尾端追加，不能換順序或刪除。
LOCALE_ORDER = ["en", "ja-JP", "fr-FR", "de-DE", "zh-CN", "zh-TW", "ko-KR"]
KEY_RE = re.compile(r"^(\d+)-")
UINT_MAX = 2**32 - 1

errors = []


def err(msg):
    errors.append(msg)
    print("ERROR", msg)


class DupKeyLoader(yaml.BaseLoader):
    """全部純量都當字串（同插件把值讀進 string）；同一個 mapping 的重複鍵記成錯誤。"""


def _construct_mapping(loader, node, deep=False):
    seen = set()
    for key_node, _ in node.value:
        key = loader.construct_object(key_node, deep=deep)
        if key in seen:
            err(f"{loader.name}: 重複鍵 {key!r}（第 {key_node.start_mark.line + 1} 行）")
        seen.add(key)
    return yaml.BaseLoader.construct_mapping(loader, node, deep)


DupKeyLoader.add_constructor(yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, _construct_mapping)


def load_yaml(root, rel):
    path = os.path.join(root, rel)
    try:
        with open(path, encoding="utf-8-sig") as f:
            loader = DupKeyLoader(f)
            loader.name = rel
            try:
                return loader.get_single_data()
            finally:
                loader.dispose()
    except FileNotFoundError:
        err(f"{rel}: 檔案不存在")
    except yaml.YAMLError as e:
        err(f"{rel}: YAML 解析失敗：{e}")
    return None


def check_enum_value(where, field, value, allowed, flags):
    values = value if flags and isinstance(value, list) else [value]
    for v in values:
        if not isinstance(v, str) or v not in allowed:
            err(f"{where}: {field} 的值 {v!r} 不是合法列舉名")


def check_mob_file(root, rel, owners):
    data = load_yaml(root, rel)
    if data is None:
        return
    if not isinstance(data, dict):
        err(f"{rel}: 頂層不是 mapping")
        return
    in_file = {}
    for key, mob in data.items():
        m = KEY_RE.match(key)
        if not m:
            err(f"{rel}: 鍵 {key!r} 不符合 <列號>-<名稱>")
            continue
        mob_id = int(m.group(1))
        if mob_id > UINT_MAX:
            err(f"{rel}: 鍵 {key!r} 的列號超出 uint32")
            continue
        if mob_id in in_file:
            err(f"{rel}: 列號 {mob_id} 在同一檔出現兩次（{in_file[mob_id]!r}、{key!r}）")
        in_file[mob_id] = key
        owners.setdefault(mob_id, []).append(f"{rel}:{key}")
        where = f"{rel}:{key}"
        if not isinstance(mob, dict):
            err(f"{where}: 內容不是 mapping")
            continue
        for field, value in mob.items():
            if field not in KNOWN_FIELDS:
                err(f"{where}: 未知欄位 {field!r}")
            elif field in FLAG_FIELDS:
                check_enum_value(where, field, value, FLAG_FIELDS[field], flags=True)
            elif field in SCALAR_FIELDS:
                check_enum_value(where, field, value, SCALAR_FIELDS[field], flags=False)
            elif field in BOOL_FIELDS:
                if value not in ("true", "false", "True", "False"):
                    err(f"{where}: {field} 的值 {value!r} 不是布林")
            elif field == "ElementalChangeTimes":
                if not isinstance(value, dict):
                    err(f"{where}: ElementalChangeTimes 不是 mapping")
                    continue
                for k, v in value.items():
                    if not k.isdigit():
                        err(f"{where}: ElementalChangeTimes 的鍵 {k!r} 不是數字")
                    check_enum_value(where, "ElementalChangeTimes", v, ELEMENTAL_CHANGE_TIME, flags=True)


def check_floor_file(root, rel):
    data = load_yaml(root, rel)
    if data is None:
        return
    if not isinstance(data, dict):
        err(f"{rel}: 頂層不是 mapping")
        return
    for k, v in data.items():
        for x in (k, v):
            if not isinstance(x, str) or not x.isdigit() or int(x) > 255:
                err(f"{rel}: {k!r}: {v!r} 不是 0～255 的樓層對照")
                break


def check_territories(root, rel):
    data = load_yaml(root, rel)
    if data is None:
        return
    if not isinstance(data, dict):
        err(f"{rel}: 頂層不是 mapping")
        return
    for name, ranges in data.items():
        ok = isinstance(ranges, list) and all(
            isinstance(r, list) and len(r) == 2 and all(isinstance(x, str) and x.isdigit() and int(x) <= 65535 for x in r)
            for r in ranges)
        if not ok:
            err(f"{rel}: {name!r} 不是 [[起, 迄], …] 的地圖編號區間")


def check_string_map(root, rel):
    data = load_yaml(root, rel)
    if data is None:
        return
    if not isinstance(data, dict):
        err(f"{rel}: 頂層不是 mapping")
        return
    for k, v in data.items():
        if not isinstance(v, str):
            err(f"{rel}: {k!r} 的值不是字串")


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..")
    root = os.path.abspath(root)
    with open(os.path.join(root, "index.json"), encoding="utf-8-sig") as f:
        index = json.load(f)
    loaders = {"MobData", "FloorData", "Territories"}
    for cls in index:
        if cls not in loaders:
            err(f"index.json: 類別 {cls!r} 插件不認得")

    owners = {}
    for rel in index.get("MobData", []):
        check_mob_file(root, rel, owners)
    for rel in index.get("FloorData", []):
        check_floor_file(root, rel)
    for rel in index.get("Territories", []):
        check_territories(root, rel)

    for mob_id, where in sorted(owners.items()):
        if len({w.rsplit(":", 1)[0] for w in where}) > 1 and mob_id not in KNOWN_DUP_IDS:
            err(f"列號 {mob_id} 跨檔重複：{where}")
    for mob_id in sorted(KNOWN_DUP_IDS):
        if len(owners.get(mob_id, [])) > 1:
            print(f"KNOWN 列號 {mob_id} 跨檔重複（已知例外）：{owners[mob_id]}")

    with open(os.path.join(root, "Localization", "locales.json"), encoding="utf-8-sig") as f:
        locales = list(json.load(f).keys())
    if locales[:len(LOCALE_ORDER)] != LOCALE_ORDER:
        err(f"Localization/locales.json: 既有語言順序變了：{locales}，應以 {LOCALE_ORDER} 開頭（只能在尾端追加）")

    for lang in locales:
        main_rel = f"Localization/{lang}/main.yml"
        if os.path.exists(os.path.join(root, main_rel)):
            check_string_map(root, main_rel)
        for cls, files in index.items():
            if cls == "Territories":
                continue
            for rel in files:
                loc_rel = f"Localization/{lang}/{rel}"
                if os.path.exists(os.path.join(root, loc_rel)):
                    check_string_map(root, loc_rel)

    print(f"mob ids: {len(owners)}, entries: {sum(len(v) for v in owners.values())}, errors: {len(errors)}")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
