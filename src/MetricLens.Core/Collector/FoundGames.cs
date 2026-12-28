using System;
using System.Collections.Generic;
using System.Linq;

namespace MetricLens.Collector
{
    // A program that was noticed as a game by its load, outside the game folders.
    public sealed class FoundGame
    {
        public string Name { get; set; } = "";
        // Without .exe.
        public string Process { get; set; } = "";
        public string Path { get; set; } = "";
        public DateTime Found { get; set; }
    }

    // The games found by their load (found-games.json in the data folder, written by the collector only), so the next time they
    // are captured as soon as they draw, however light they are. The viewer lists them; "Not a game" there puts the program on
    // CollectorSettings.GameIgnore, which always wins over this list.
    public sealed class FoundGames
    {
        public const int Most = 100;

        public List<FoundGame> Games { get; set; } = new List<FoundGame>();

        public static FoundGames Load()
        {
            var f = Json.Read<FoundGames>(Paths.FoundGames) ?? new FoundGames();
            f.Games = (f.Games ?? new List<FoundGame>()).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Name) && !string.IsNullOrWhiteSpace(g.Path) && !string.IsNullOrWhiteSpace(g.Process)).Take(Most).ToList();
            return f;
        }

        public void Save() { Json.Write(Paths.FoundGames, this); }

        public FoundGame ByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string same = Unversioned(path);
            return Games.FirstOrDefault(g => string.Equals(Unversioned(g.Path), same, StringComparison.OrdinalIgnoreCase));
        }

        // A Store app's folder has its version in its name, which changes with every update: only the part before it counts.
        static string Unversioned(string path)
        {
            const string apps = @"\WindowsApps\";
            int at = path.IndexOf(apps, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return path;
            int cut = path.IndexOf('_', at + apps.Length), end = path.IndexOf('\\', at + apps.Length);
            return cut > 0 && end > cut ? path.Substring(0, cut) + path.Substring(end) : path;
        }

        // The oldest goes when the list is full.
        public void Add(FoundGame g)
        {
            if (ByPath(g.Path) != null) return;
            if (Games.Count >= Most) Games.RemoveAt(0);
            Games.Add(g);
        }
    }
}
