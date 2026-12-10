using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class NativeCatalog
{
    internal readonly string File, Title, RawTitle;
    internal readonly CdMission[] Missions;

    private NativeCatalog(string file, string title, string rawTitle, CdMission[] missions)
    {
        File = file;
        Title = title;
        RawTitle = rawTitle;
        Missions = missions;
    }

    internal static NativeCatalog[] Load(string disc)
    {
        string[] paths = Directory.GetFiles(Path.Combine(disc, "CMOBASE"), "*.MIS");
        Array.Sort(paths, StringComparer.OrdinalIgnoreCase);
        if (paths.Length == 0) throw new InvalidDataException("The CD has no mission catalogs in CMOBASE.");
        return Array.ConvertAll(paths, Read);
    }

    internal static NativeCatalog Read(string path)
    {
        string title;
        var missions = CdMission.ReadCatalog(path, out title);
        return new NativeCatalog(Path.GetFileName(path), DisplayText(title), title, missions);
    }

    internal static string DisplayText(string text)
    {
        // A pipe followed by a letter changes color in the CD's text markup.
        return System.Text.RegularExpressions.Regex.Replace(text, @"\|[A-Za-z]", "");
    }
}

internal sealed class NativePilotLog
{
    private sealed class Sortie
    {
        public string Disc { get; set; }
        public string Pilot { get; set; }
        public int? PilotSlot { get; set; }
        public string Catalog { get; set; }
        public int Mission { get; set; }
        public int Score { get; set; }
        public int Kills { get; set; }
        public bool Succeeded { get; set; }
        public bool AircraftLost { get; set; }
    }

    private readonly string path, disc;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();

    internal NativePilotLog(string path, string disc)
    {
        this.path = path;
        this.disc = Path.GetFullPath(disc).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    internal static NativePilotLog ForDisc(string disc)
    {
        return new NativePilotLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pilot-progress.jsonl"), disc);
    }

    internal Func<CdFlightDebrief, bool, bool> BindDirectMission(NativeCatalog catalog, int mission,
        Action<string> reportError)
    {
        var pilot = new NativePilotProgress();
        try { Replay(new[] { pilot }, new[] { catalog }); }
        catch (IOException) { reportError("Pilot progress could not be read."); }
        catch (UnauthorizedAccessException) { reportError("Pilot progress could not be read."); }
        return (result, succeeded) =>
        {
            bool setback = pilot.RecordSortie(catalog, mission, result, succeeded);
            try { Append(pilot.Name, catalog.File, mission, result, succeeded, pilot.SaveSlot); }
            catch (IOException) { reportError("The latest result could not be saved."); }
            catch (UnauthorizedAccessException) { reportError("The latest result could not be saved."); }
            return setback;
        };
    }

    internal void Append(string pilot, string catalog, int mission, CdFlightDebrief debrief, bool succeeded,
        int? pilotSlot = null)
    {
        var result = new Sortie
        {
            Disc = disc,
            Pilot = pilot,
            PilotSlot = pilotSlot,
            Catalog = catalog,
            Mission = mission,
            Score = debrief.Score,
            Kills = debrief.DestroyedEnemies,
            Succeeded = succeeded,
            AircraftLost = debrief.AircraftLost
        };
        byte[] line = Encoding.UTF8.GetBytes("\n" + json.Serialize(result) + "\n");
        using (var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            file.Write(line, 0, line.Length);
            file.Flush(true);
        }
    }

    internal void Replay(NativePilotProgress[] profiles, NativeCatalog[] catalogs)
    {
        if (!File.Exists(path)) return;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(file, Encoding.UTF8))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0 || line.Length > 4096) continue;
                Sortie result;
                try { result = json.Deserialize<Sortie>(line); }
                catch (ArgumentException) { continue; }
                catch (InvalidOperationException) { continue; }
                if (result == null || !String.Equals(result.Disc, disc, StringComparison.OrdinalIgnoreCase) ||
                    result.Score < 0 || result.Kills < 0 || result.Mission < 0) continue;
                var pilot = Array.Find(profiles, entry => entry.Name == result.Pilot &&
                    (!result.PilotSlot.HasValue || entry.SaveSlot == result.PilotSlot.Value));
                var catalog = Array.Find(catalogs, entry => String.Equals(entry.File, result.Catalog,
                    StringComparison.OrdinalIgnoreCase));
                if (pilot == null || catalog == null || result.Mission >= catalog.Missions.Length) continue;
                var debrief = new CdFlightDebrief
                {
                    Score = result.Score,
                    DestroyedEnemies = result.Kills,
                    AircraftLost = result.AircraftLost
                };
                pilot.RecordSortie(catalog, result.Mission, debrief, result.Succeeded);
            }
        }
    }
}

internal sealed class NativePilotProgress
{
    private readonly System.Collections.Generic.Dictionary<CdMission, int?> cleared =
        new System.Collections.Generic.Dictionary<CdMission, int?>();
    private readonly System.Collections.Generic.HashSet<int> awardedCampaigns =
        new System.Collections.Generic.HashSet<int>();
    private readonly StringBuilder awards = new StringBuilder(10);
    internal string Awards { get { return awards.ToString(); } }
    internal readonly string Name;
    internal readonly int SaveSlot;
    internal long Score { get; private set; }
    internal long MissionsCompleted { get; private set; }
    internal long EnemiesDestroyed { get; private set; }
    internal int MissionsCleared { get { return cleared.Count; } }
    internal bool Cleared(CdMission mission) { return cleared.ContainsKey(mission); }
    internal bool CanFly(CdMission[] missions, int index)
    {
        var mission = missions[index];
        if (!mission.CampaignGate || Cleared(mission)) return true;
        int completedBefore = 0;
        for (int i = 0; i < index; i++)
            if (Cleared(missions[i])) completedBefore++;
        return completedBefore == index;
    }
    internal NativePilotProgress(string name = "New pilot session", int saveSlot = -1)
    {
        Name = name;
        SaveSlot = saveSlot;
    }

    internal int? BestScore(CdMission mission)
    {
        int? score;
        return cleared.TryGetValue(mission, out score) ? score : null;
    }

    internal void Record(CdMission mission, CdFlightDebrief result, bool succeeded)
    {
        EnemiesDestroyed += result.DestroyedEnemies;
        if (!succeeded) return;
        Score += result.Score;
        MissionsCompleted++;
        cleared[mission] = Math.Max(BestScore(mission) ?? 0, result.Score);
    }

    private static int CampaignNumber(NativeCatalog catalog)
    {
        int id;
        return Int32.TryParse(Path.GetFileNameWithoutExtension(catalog.File), out id) && id >= 0 && id <= 9 ? id : -1;
    }

    internal bool RecordSortie(NativeCatalog catalog, int index, CdFlightDebrief result, bool succeeded)
    {
        var mission = catalog.Missions[index];
        int campaign = CampaignNumber(catalog);
        Record(mission, result, succeeded);
        if (campaign < 0) return false;
        if (succeeded)
        {
            if (mission.CampaignAward.HasValue)
            {
                awardedCampaigns.Add(campaign);
                AddAward((char)(mission.CampaignAward.Value + 1));
            }
            return false;
        }
        if (!result.AircraftLost || awardedCampaigns.Contains(campaign)) return false;

        bool setback = false;
        for (int i = index; i >= Math.Max(0, index - 1); i--)
            if (catalog.Missions[i].CampaignGate) setback |= cleared.Remove(catalog.Missions[i]);
        return setback;
    }

    private void AddAward(char glyph)
    {
        if (glyph >= 1 && glyph <= 10 && Awards.IndexOf(glyph) < 0) awards.Append(glyph);
    }

    internal static NativePilotProgress[] ReadDosSave(string path, NativeCatalog[] catalogs)
    {
        byte[] data = File.ReadAllBytes(path);
        const int recordSize = 43, pilotCount = 8, nameOffset = 8, nameWidth = 23, badgeOffset = 31;
        const int completedOffset = 0x1da, scoreOffset = 0x1fa, killsOffset = 0x21a, statusOffset = 0x23a,
            awardOffset = 0x55a;
        if (data.Length != 1450) throw new InvalidDataException("The DOS pilot file has an unexpected length.");
        var pilots = new System.Collections.Generic.List<NativePilotProgress>();
        var encoding = System.Text.Encoding.GetEncoding(437);
        for (int i = 0; i < pilotCount; i++)
        {
            int start = i * recordSize + nameOffset;
            int end = start;
            while (end < start + nameWidth && data[end] != 0xfc && data[end] >= 32) end++;
            string name = encoding.GetString(data, start, end - start).Trim();
            if (name.Length == 0) continue;
            var pilot = new NativePilotProgress(name, i)
            {
                MissionsCompleted = BitConverter.ToUInt32(data, completedOffset + i * 4),
                Score = BitConverter.ToUInt32(data, scoreOffset + i * 4),
                EnemiesDestroyed = BitConverter.ToUInt32(data, killsOffset + i * 4)
            };
            for (int j = 0; j < 10; j++) pilot.AddAward((char)data[i * recordSize + badgeOffset + j]);
            foreach (var catalog in catalogs)
            {
                int id = CampaignNumber(catalog);
                if (id < 0) continue;
                if (data[awardOffset + i * 10 + id] == 1) pilot.awardedCampaigns.Add(id);
                for (int mission = 0; mission < Math.Min(10, catalog.Missions.Length); mission++)
                    if (data[statusOffset + i * 100 + id * 10 + mission] == 1) pilot.cleared[catalog.Missions[mission]] = null;
            }
            pilots.Add(pilot);
        }
        return pilots.ToArray();
    }
}
