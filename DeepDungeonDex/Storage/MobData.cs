using YamlDotNet.Serialization;

namespace DeepDungeonDex.Storage;

public class MobData : ILoad<MobData>
{
    public Dictionary<uint, Mob> MobDictionary { get; set; } = new();

    public MobData Load(string str)
    {
        var mobs = StorageHandler.Deserializer.Deserialize<Dictionary<string, Mob>>(str);
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (mobs is null) return this;
        foreach (var (key, value) in mobs)
        {
            var splitInd = key.IndexOf('-');
            var id = uint.Parse(key[..splitInd]);
            var name = key[(splitInd + 1)..];
            value.Name = name;
            // Id 標了 [YamlIgnore]，不在這裡補上就永遠是 0，Main.SetTarget「同一隻就不重查」的提早返回對已知怪永遠不成立。
            value.Id = id;
            MobDictionary.Add(id, value);
        }
        return this;
    }

    public void Dispose()
    {
        MobDictionary.Clear();
    }
    object ILoad.Load(string str) => Load(str);
}

public record Mob
{
    private string[][] _description = Array.Empty<string[]>();

    [YamlIgnore] 
    public string Name { get; set; } = "";
    [YamlIgnore]
    public uint Id { get; set; }

    [YamlIgnore]
    public string[][]? Description
    {
        get => _description;
        set
        {
            if(value is null)
                return;
            _description = value;
            JoinedProcessedDescription = string.Join("\n", _description.Select(t => string.Join(" ", t)));
        }
    }

    [YamlIgnore]
    public string[] ProcessedDescription { get; private set; } = Array.Empty<string>();

    [YamlIgnore] 
    public string JoinedProcessedDescription { get; private set; } = "";
    [YamlIgnore]
    public float LastProcessedWidth { get; set; }

    private Weakness _weakness;

    public Weakness Weakness
    {
        get => _weakness;
        set
        {
            _weakness = value;
            HasWeakness = true;
        }
    }

    /// <summary>資料有寫 Weakness 欄位才為 true：YAML 缺這個欄位時不會呼叫上面的 setter。
    /// 沒寫與寫明全部不吃都會讀成 0，只能靠它區分。</summary>
    [YamlIgnore]
    public bool HasWeakness { get; private set; }

    /// <summary>非頭目的資料沒寫弱點＝不知道；頭目沒寫照舊當成全部不吃。
    /// IPC 回 -1 與主視窗畫成未知都讀這一條，不要各寫一份條件。</summary>
    [YamlIgnore]
    public bool IsWeaknessUnknown => !HasWeakness && Aggro != Aggro.Boss;
    public Aggro Aggro { get; set; }
    public Threat Threat { get; set; }
    public ContentType InstanceContentType { get; set; }
    public Dictionary<uint, ElementalChangeTime> ElementalChangeTimes { get; set; } = new();
    public ElementalType MutatedElementalType { get; set; }
    public bool IsMutation { get; set; }
    public bool IsAaptation { get; set; }
    [YamlIgnore] public bool IsGenerated { get; set; } = false;

    public void ProcessDescription(float width)
    {
        ProcessedDescription = Wrap(Description!, width, static s => ImGui.CalcTextSize(s).X);
    }

    /// <summary>
    /// 把備註接成不超過 <paramref name="width"/> 的行：先依半形空白分出的詞接；單一個詞本身就放不下時
    /// （沒有空白的中文整句）改成逐字斷，不拆代理字對。放得下的詞照舊整個搬，英文的結果和逐詞斷行相同。
    /// </summary>
    public static string[] Wrap(string[][] description, float width, Func<string, float> measure)
    {
        var strList = new List<string>();
        foreach (var t1 in description)
        {
            var s = "";
            foreach (var t in t1)
            {
                if (measure(s + t + " ") < width)
                {
                    s += t + " ";
                    continue;
                }
                if (s.Length > 0)
                    strList.Add(s[..^1]);
                if (measure(t + " ") < width)
                {
                    s = t + " ";
                    continue;
                }
                var chunk = "";
                for (var i = 0; i < t.Length; i++)
                {
                    var len = char.IsHighSurrogate(t[i]) && i + 1 < t.Length && char.IsLowSurrogate(t[i + 1]) ? 2 : 1;
                    var c = t.Substring(i, len);
                    i += len - 1;
                    if (chunk.Length > 0 && measure(chunk + c) >= width)
                    {
                        strList.Add(chunk);
                        chunk = "";
                    }
                    chunk += c;
                }
                s = chunk + " ";
            }
            if (s.Length > 0)
                strList.Add(s[..^1]);
        }
        return strList.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
    }

    public override string ToString() => $"""
                                          Name: {Name}
                                          Id: {Id}
                                          Weakness: {Weakness}
                                          Aggro: {Aggro}
                                          Threat: {Threat}
                                          Description:
                                             {JoinedProcessedDescription}
                                          InstanceContentType: {InstanceContentType}
                                          ElementalChangeTimes: {ElementalChangeTimes}
                                          MutatedElementalType: {MutatedElementalType}
                                          IsMutation: {IsMutation}
                                          IsAaptation: {IsAaptation}
                                          """;
}

[Flags]
public enum Weakness : ushort
{
    None = 0x00,
    Stun = 0x01,
    Heavy = 0x02,
    Slow = 0x04,
    Sleep = 0x08,
    Bind = 0x10,
    Undead = 0x20, // currently only for mobs in PotD floors 51-200
    StunUnknown = 0x40 | Stun,
    HeavyUnknown = 0x80 | Heavy,
    SlowUnknown = 0x100 | Slow,
    SleepUnknown = 0x200 | Sleep,
    BindUnknown = 0x400 | Bind,
    UndeadUnknown = 0x800 | Undead,
    All = Stun | Heavy | Slow | Sleep | Bind,
    AllUnknown = StunUnknown | HeavyUnknown | SlowUnknown | SleepUnknown | BindUnknown
}

public enum Aggro : byte
{
    Undefined,
    Sight,
    Sound,
    Proximity,
    Boss,
    // currently unused but will be used in the future for enemies in other content
    Bloodlust,
    Magic
}

public enum Threat : byte
{
    Undefined,
    Easy,
    Caution,
    Dangerous,
    Vicious
}

[Flags]
public enum ContentType : uint
{
    None = 1,
    Raid = 1 << 1,
    Dungeon = 1 << 2,
    GuildOrder = 1 << 3,
    Trial = 1 << 4,
    CrystallineConflict = 1 << 5,
    Frontlines = 1 << 6,
    QuestBattle = 1 << 7,
    BeginnerTraining = 1 << 8,
    DeepDungeon = 1 << 9,
    TreasureHuntDungeon = 1 << 10,
    SeasonalDungeon = 1 << 11,
    RivalWing = 1 << 12,
    MaskedCarnivale = 1 << 13,
    Mahjong = 1 << 14,
    GoldSaucer = 1 << 15,
    OceanFishing = 1 << 16,
    UnrealTrial = 1 << 17,
    TripleTriad = 1 << 18,
    VariantDungeon = 1 << 19,
    CriterionDungeon = 1 << 20,
    BondingCeremony = 1 << 21,
    PublicTripleTriad = 1 << 22,
    Eureka = 1 << 23,
    CalamityRetold = 1 << 24, // seems to be only for the rising event in 2018
    LeapOfFaith = 1 << 25,
    Diadem = 1 << 26,
    Bozja = 1 << 27,
    Delubrum = 1 << 28,
    IslandSanctuary = 1 << 29,
    FallGuys = 1 << 30,
}

[Flags]
public enum ElementalChangeTime : byte
{
    None,
    Night,
    Day,
    Both = Night | Day
}

public enum ElementalType : byte
{

}

public static class MobDataExtensions
{
    public static Mob? GetData(this MobData data, uint key)
    {
        return data.MobDictionary.TryGetValue(key, out var value) ? value : null;
    }

    public static Mob? GetData(this IEnumerable<MobData> data, uint key)
    {
        return data.FirstOrDefault(l => l.MobDictionary.ContainsKey(key))?.MobDictionary[key];
    }

    public static uint GetColor(this Threat threat) => threat switch
    {
        Threat.Easy => 0xFF00FF00,
        Threat.Caution => 0xFF00FFFF,
        Threat.Dangerous => 0xFF0000FF,
        Threat.Vicious => 0xFFFF00FF,
        _ => 0xFFFFFFFF
    };

    public static bool HasAnyFlag(this ContentType type, ContentType flag) => (type & flag) != 0;

    public static bool HasUnknownFlag(this Weakness weakness, Weakness flag) =>
        weakness.HasFlag((Weakness)((int)flag << 6));
}

