using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class CdMission
{
    internal readonly string Title;
    internal readonly string Briefing;
    internal readonly bool CampaignGate;
    internal readonly int? CampaignAward;
    internal readonly string PaletteFile, HeightFile, ColorFile, SkyFile;
    internal readonly int StartX, StartY, StartHeading;
    internal readonly string[] Assets;
    internal readonly CdMissionSetup Setup;
    internal readonly CdMissionDirective[] Directives;
    internal readonly CdWindWindow[] Winds;
    internal readonly CdTerrainOverlay[] Overlays;
    internal readonly CdWeatherWindow[] Weather;
    internal readonly CdObjectPlacement[] FuelPlacements;
    internal readonly CdObjectPlacement[] GroundPlacements;
    internal readonly bool SupportsObjectiveCompletion;
    internal readonly int ObjectiveCount;
    internal readonly int EnemyCount;
    internal readonly CdObjectPlacement PlayerPlacement;

    private CdMission(string title, string briefing, string[] assets, int[] start, string[] setup,
        CdMissionDirective[] directives, bool campaignGate, int? campaignAward)
    {
        Title = title;
        Briefing = briefing;
        CampaignGate = campaignGate;
        CampaignAward = campaignAward;
        PaletteFile = AssetName(assets[0]);
        HeightFile = AssetName(assets[1]);
        ColorFile = AssetName(assets[2]);
        SkyFile = AssetName(assets[3]);
        StartX = start[0];
        StartY = start[1];
        StartHeading = start[2];
        Assets = assets;
        Setup = CdMissionSetup.Parse(setup);
        Directives = directives;
        var winds = new List<CdWindWindow>();
        var overlays = new List<CdTerrainOverlay>();
        var weather = new List<CdWeatherWindow>();
        foreach (var directive in directives)
        {
            if (directive.Opcode.Equals("W", StringComparison.OrdinalIgnoreCase))
                winds.Add(CdWindWindow.Parse(directive.Operands));
            if (directive.Opcode.Equals("F", StringComparison.OrdinalIgnoreCase))
                overlays.Add(CdTerrainOverlay.Parse(directive.Operands));
            if (directive.Opcode.Equals("S", StringComparison.OrdinalIgnoreCase) ||
                directive.Opcode.Equals("R", StringComparison.OrdinalIgnoreCase))
                weather.Add(CdWeatherWindow.Parse(directive.Opcode, directive.Operands));
        }
        Winds = winds.ToArray();
        Overlays = overlays.ToArray();
        Weather = weather.ToArray();
        GroundPlacements = Array.ConvertAll(Array.FindAll(Directives,
            directive => WorldObjectAsset(directive.Placement) != null), directive => directive.Placement);
        FuelPlacements = Array.FindAll(GroundPlacements, UsesFuelSprite);
        var player = Array.FindLast(Directives, directive => directive.Placement != null && directive.Placement.Type == 0);
        PlayerPlacement = player == null ? null : player.Placement;
        ObjectiveCount = Array.FindAll(Directives, directive => directive.Placement != null && directive.Placement.Marked).Length;
        EnemyCount = Array.FindAll(Directives, directive => directive.Placement != null && directive.Placement.CountsAsEnemy).Length;
        SupportsObjectiveCompletion = ObjectiveCount > 0 &&
            ObjectiveCount == Array.FindAll(GroundPlacements, placement => placement.Marked).Length;
    }

    internal bool UsesFuelSprite(CdObjectPlacement placement)
    {
        return String.Equals(WorldObjectAsset(placement), "FUEL.RLE", StringComparison.OrdinalIgnoreCase);
    }

    internal string ResourceFile(int index)
    {
        string name = AssetName(Assets[index]);
        return index == 7 || index == 9 ? Path.ChangeExtension(name, ".DTA") : name;
    }

    internal string WorldObjectAsset(CdObjectPlacement placement)
    {
        if (placement == null || (!placement.HasTankTurret && !placement.IsConvoyVehicle && !placement.IsShip &&
            !placement.UsesPursuitMovement && !placement.IsEscort && !placement.IsSupportHelicopter && placement.Type != 3))
            return null;
        const int firstObjectAsset = 11;
        int index = firstObjectAsset + (placement.Operands[1] & 255);
        return index < Assets.Length ? AssetName(Assets[index]) : null;
    }

    internal string TurretAsset(CdObjectPlacement placement)
    {
        if (!placement.HasTankTurret && !placement.IsHokeLauncher) return null;
        const int firstObjectAsset = 11;
        int index = firstObjectAsset + (placement.Operands[2] & 255);
        return index < Assets.Length ? AssetName(Assets[index]) : null;
    }

    internal string PlayerSpriteAsset(int operand)
    {
        if (PlayerPlacement == null) return null;
        int index = 11 + (PlayerPlacement.Operands[operand] & 255);
        return index < Assets.Length ? AssetName(Assets[index]) : null;
    }

    internal static CdMission[] ReadCatalog(string path)
    {
        string title;
        return ReadCatalog(path, out title);
    }

    internal static CdMission[] ReadCatalog(string path, out string title)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0 || bytes.Length > 1024 * 1024)
            throw new InvalidDataException("Unexpected mission catalog size.");
        if (bytes[0] != '{')
        {
            byte[] key = bytes[0] == 0x78
                ? new byte[] { 3, 6, 18, 17 }
                : new byte[] { 163, 166, 162, 58, 138, 61, 170, 126 };
            for (int i = 0; i < bytes.Length; i++) bytes[i] ^= key[i % key.Length];
        }
        string decoded = Encoding.GetEncoding(437).GetString(bytes).TrimEnd('\0', '\x1a');
        var missions = new List<CdMission>();
        int next = 0;
        title = ReadHeading(decoded, ref next);
        while (next < decoded.Length)
        {
            while (next < decoded.Length && Char.IsWhiteSpace(decoded[next])) next++;
            if (next == decoded.Length) break;
            try
            {
                missions.Add(ReadRecord(decoded, ref next));
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException(String.Format("{0}, record {1}: {2}",
                    Path.GetFileName(path), missions.Count, error.Message), error);
            }
        }
        if (missions.Count == 0) throw new InvalidDataException("The mission catalog contains no records.");
        return missions.ToArray();
    }

    private static CdMission ReadRecord(string decoded, ref int next)
    {
        string title = ReadHeading(decoded, ref next);
        bool campaignGate = next < decoded.Length && decoded[next] == '*';
        int? campaignAward = null;
        if (campaignGate)
        {
            next++;
            if (next < decoded.Length && decoded[next] >= '0' && decoded[next] <= '9')
                campaignAward = decoded[next++] - '0';
        }
        int end = decoded.IndexOf('{', next);
        if (end < 0) end = decoded.Length;
        string[] sections = decoded.Substring(next, end - next).Split('<');
        if (sections.Length < 3)
            throw new InvalidDataException("Mission record is missing its asset or setup section.");
        string[] assets = ReadLines(sections[1]);
        string[] setup = ReadLines(sections[2]);
        const int setupFields = 6;
        if (assets.Length < 4 || setup.Length < setupFields)
            throw new InvalidDataException("Mission record is missing terrain or start fields.");
        var header = new string[setupFields];
        Array.Copy(setup, header, setupFields);
        var directives = new CdMissionDirective[setup.Length - setupFields];
        for (int i = 0; i < directives.Length; i++)
            directives[i] = CdMissionDirective.Parse(setup[i + setupFields]);
        next = end;
        return new CdMission(title, sections[0].Trim(), assets, ReadStart(setup[1]), header, directives, campaignGate, campaignAward);
    }

    private static string ReadHeading(string text, ref int offset)
    {
        if (offset >= text.Length || text[offset] != '{')
            throw new InvalidDataException("Expected a mission catalog heading.");
        int end = text.IndexOf('}', offset + 1);
        if (end < 0) throw new InvalidDataException("Unclosed mission catalog heading.");
        string heading = text.Substring(offset + 1, end - offset - 1).Trim();
        offset = end + 1;
        return heading;
    }

    private static string[] ReadLines(string section)
    {
        var lines = new List<string>();
        foreach (string raw in section.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int comment = raw.IndexOf(';');
            string line = (comment < 0 ? raw : raw.Substring(0, comment)).Trim();
            if (line.Length != 0) lines.Add(line);
        }
        return lines.ToArray();
    }

    internal static string AssetName(string line)
    {
        string[] tokens = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) throw new InvalidDataException("Mission asset filename is missing.");
        string name = tokens[0];
        if (name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name == "." || name == "..")
            throw new InvalidDataException("Mission assets must be local filenames.");
        return name;
    }

    private static int[] ReadStart(string line)
    {
        string[] fields = line.Split(',');
        var start = new int[3];
        if (fields.Length != start.Length)
            throw new InvalidDataException("Expected three mission start fields.");
        for (int i = 0; i < start.Length; i++)
        {
            int limit = i == 2 ? 256 : 1024;
            if (!Int32.TryParse(fields[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out start[i]) ||
                start[i] < 0 || start[i] >= limit)
                throw new InvalidDataException("Mission start coordinate or heading is out of range.");
        }
        return start;
    }
}

internal sealed class CdWeatherWindow
{
    internal readonly bool Rain;
    internal readonly int Start, End;
    internal readonly int[] Tint;

    private CdWeatherWindow(bool rain, int start, int end, int[] tint)
    {
        Rain = rain;
        Start = start;
        End = end;
        Tint = tint;
    }

    internal static CdWeatherWindow Parse(string opcode, string[] fields)
    {
        if (fields.Length != 2 && fields.Length != 5)
            throw new InvalidDataException("Weather requires a start tick, end tick, and optional RGB tint.");
        var values = new int[fields.Length];
        for (int i = 0; i < values.Length; i++)
            if (!Int32.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                throw new InvalidDataException("Weather contains an invalid numeric field.");
        if (values[0] > values[1])
            throw new InvalidDataException("Weather ends before it starts.");
        return new CdWeatherWindow(opcode.Equals("R", StringComparison.OrdinalIgnoreCase), values[0], values[1],
            fields.Length == 5 ? new[] { values[2] & 255, values[3] & 255, values[4] & 255 } : null);
    }
}

internal sealed class CdTerrainOverlay
{
    internal readonly string Asset;
    internal readonly int X, Y;
    internal readonly int? Extra;

    private CdTerrainOverlay(string asset, int x, int y, int? extra)
    {
        Asset = asset;
        X = x;
        Y = y;
        Extra = extra;
    }

    internal static CdTerrainOverlay Parse(string[] fields)
    {
        int x, y, extra = 0;
        if (fields.Length < 3 || fields.Length > 4 ||
            !Int32.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out x) ||
            !Int32.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out y) ||
            x >= 1024 || y >= 1024 ||
            (fields.Length == 4 && !Int32.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out extra)))
            throw new InvalidDataException("Invalid terrain overlay location or operand.");
        return new CdTerrainOverlay(CdMission.AssetName(fields[0]), x, y, fields.Length == 4 ? (int?)extra : null);
    }
}

internal sealed class CdMissionSetup
{
    internal readonly int TerrainMode, TimeBudget;
    internal readonly bool AlternateObjectMode;
    internal readonly int[] EquipmentPair, WeaponLoads, SystemSettings;
    internal readonly int EnduranceSetting;

    private CdMissionSetup(int terrainMode, bool alternate, int[] equipmentPair, int[] weaponLoads,
        int timeBudget, int[] systemSettings, int enduranceSetting)
    {
        TerrainMode = terrainMode;
        AlternateObjectMode = alternate;
        EquipmentPair = equipmentPair;
        WeaponLoads = weaponLoads;
        TimeBudget = timeBudget;
        SystemSettings = systemSettings;
        EnduranceSetting = enduranceSetting;
    }

    internal static CdMissionSetup Parse(string[] rows)
    {
        string mode = rows[0];
        bool alternate = mode.StartsWith("A", StringComparison.OrdinalIgnoreCase);
        int terrainMode = Numbers(alternate ? mode.Substring(1) : mode, 1)[0];
        if (terrainMode > 5) throw new InvalidDataException("Unsupported terrain mode in the mission setup.");
        int[] systemFields = Numbers(rows[5], 9);
        var systems = new int[8];
        Array.Copy(systemFields, systems, systems.Length);
        return new CdMissionSetup(terrainMode, alternate, Numbers(rows[2], 2), Numbers(rows[3], 6),
            Numbers(rows[4], 1)[0], systems, systemFields[8]);
    }

    private static int[] Numbers(string text, int count)
    {
        MatchCollection runs = Regex.Matches(text, "[0-9]+");
        if (runs.Count < count)
            throw new InvalidDataException("Missing numeric fields in mission setup.");
        var fields = new int[count];
        for (int i = 0; i < count; i++)
            if (!Int32.TryParse(runs[i].Value, NumberStyles.None, CultureInfo.InvariantCulture, out fields[i]))
                throw new InvalidDataException("Numeric field in mission setup exceeds the supported range.");
        return fields;
    }
}

internal sealed class CdWindWindow
{
    internal readonly int Start, End, Heading, Strength;

    private CdWindWindow(int start, int end, int heading, int strength)
    {
        Start = start;
        End = end;
        Heading = heading;
        Strength = strength;
    }

    internal static CdWindWindow Parse(string[] fields)
    {
        int start, end, heading, strength = 50;
        if (fields.Length < 3 || fields.Length > 4 ||
            !ReadField(fields[0], out start) || !ReadField(fields[1], out end) ||
            !ReadField(fields[2].Split('.')[0], out heading) ||
            (fields.Length == 4 && !ReadField(fields[3], out strength)) ||
            start > end || heading > 255 || strength > 255)
            throw new InvalidDataException("Invalid wind directive. Expected start, end, heading, and optional strength.");
        return new CdWindWindow(start, end, heading, strength);
    }

    private static bool ReadField(string field, out int value)
    {
        return Int32.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}

internal sealed class CdMissionDirective
{
    internal readonly string Source;
    internal readonly string Opcode;
    internal readonly string[] Operands;
    internal readonly CdObjectPlacement Placement;

    private CdMissionDirective(string source, string opcode, string[] operands, CdObjectPlacement placement)
    {
        Source = source;
        Opcode = opcode;
        Operands = operands;
        Placement = placement;
    }

    internal static CdMissionDirective Parse(string source)
    {
        string[] fields = source.Split(',');
        for (int i = 0; i < fields.Length; i++) fields[i] = fields[i].Trim();
        string opcode = fields[0];
        var operands = new string[fields.Length - 1];
        Array.Copy(fields, 1, operands, 0, operands.Length);
        bool marked = opcode.StartsWith("*", StringComparison.Ordinal);
        int objectType;
        CdObjectPlacement placement = null;
        if (Int32.TryParse(marked ? opcode.Substring(1) : opcode, NumberStyles.None,
            CultureInfo.InvariantCulture, out objectType))
        {
            // The CD reader looks for decimal digit runs rather than requiring a comma between numbers.
            var numbers = new List<int>();
            foreach (string operand in operands)
            {
                foreach (Match run in Regex.Matches(operand, "[0-9]+"))
                {
                    int value;
                    if (!Int32.TryParse(run.Value, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                        throw new InvalidDataException("Object placement contains an out-of-range number.");
                    numbers.Add(value);
                }
            }
            if (numbers.Count < 6)
                throw new InvalidDataException("Object placement is missing its location or heading.");
            placement = new CdObjectPlacement(objectType, marked, numbers.ToArray());
        }
        return new CdMissionDirective(source, opcode, operands, placement);
    }
}

internal sealed class CdObjectPlacement
{
    internal readonly int Type;
    internal readonly bool Marked;
    internal readonly int[] Operands;

    internal CdObjectPlacement(int type, bool marked, int[] operands)
    {
        Type = type;
        Marked = marked;
        Operands = operands;
    }

    // World coordinates have 22 fractional bits in a 32-bit accumulator.
    internal int X { get { return Operands[3] & 1023; } }
    internal int Y { get { return Operands[4] & 1023; } }
    internal int Heading { get { return Operands[5]; } }
    internal bool HasTankTurret { get { return Type == 2 || Type == 5 || Type == 15 || IsAirDefenseTank; } }
    internal bool IsAirDefenseTank { get { return Type == 16 || Type == 17; } }
    internal bool IsConvoyVehicle { get { return Type == 9 || Type == 10; } }
    internal bool IsShip { get { return Type >= 12 && Type <= 14; } }
    internal bool IsPursuitHelicopter { get { return Type == 7 || Type == 8; } }
    internal bool IsHokeLauncher { get { return Type == 1 || Type == 6; } }
    internal bool UsesPursuitMovement { get { return IsPursuitHelicopter || IsHokeLauncher; } }
    internal bool IsEscort { get { return Type == 4; } }
    internal bool IsSupportHelicopter { get { return Type == 11; } }
    internal bool CanBeTargeted { get { return Type >= 1 && Type <= 17 && (Operands[0] & 255) <= 4; } }
    internal bool CountsAsEnemy { get { return (Operands[0] & 255) == 2 || (Operands[0] & 255) == 3; } }
    internal int Durability { get { return Operands.Length > 6 ? Operands[6] & 255 : 0; } }
}
