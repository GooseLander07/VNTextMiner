using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;

namespace OverlayApp.Services
{
    public class JlptService
    {
        private Dictionary<string, int> _cache = new Dictionary<string, int>();
        private string _dbPath;
        private string _csvPath;

        public JlptService()
        {
            string baseDir = AppContext.BaseDirectory;

            // CHANGED: DB is now in the root folder (same as OverlayApp.exe)
            _dbPath = Path.Combine(baseDir, "jlpt.db");

            // CSV can still be in root or dic (flexible)
            _csvPath = Path.Combine(baseDir, "jlpt.csv");
            if (!File.Exists(_csvPath)) _csvPath = Path.Combine(baseDir, "dic", "jlpt.csv");

            Initialize();
        }

        private void Initialize()
        {
            if (!File.Exists(_dbPath) || new FileInfo(_dbPath).Length == 0)
            {
                if (File.Exists(_csvPath)) ImportCsvToSqlite();
            }

            if (File.Exists(_dbPath)) LoadFromSqlite();
        }

        private void ImportCsvToSqlite()
        {
            try
            {
                using (var conn = new SqliteConnection($"Data Source={_dbPath}"))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "CREATE TABLE IF NOT EXISTS jlpt (word TEXT PRIMARY KEY, level INTEGER)";
                        cmd.ExecuteNonQuery();
                    }

                    using (var trans = conn.BeginTransaction())
                    {
                        var cmd = conn.CreateCommand();
                        cmd.Transaction = trans;
                        cmd.CommandText = "INSERT OR IGNORE INTO jlpt (word, level) VALUES ($w, $l)";
                        var pWord = cmd.CreateParameter(); pWord.ParameterName = "$w"; cmd.Parameters.Add(pWord);
                        var pLevel = cmd.CreateParameter(); pLevel.ParameterName = "$l"; cmd.Parameters.Add(pLevel);

                        var levelRegex = new Regex(@"JLPT_?N?(\d)", RegexOptions.Compiled);

                        foreach (var line in File.ReadLines(_csvPath))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;

                            var lvlMatch = levelRegex.Match(line);
                            if (!lvlMatch.Success) continue;
                            if (!int.TryParse(lvlMatch.Groups[1].Value, out int level)) continue;

                            var parts = line.Split(',');
                            if (parts.Length == 0) continue;

                            string word = parts[0].Trim().Trim('"');
                            if (string.IsNullOrWhiteSpace(word) || word == "expression") continue;

                            pWord.Value = word;
                            pLevel.Value = level;
                            cmd.ExecuteNonQuery();
                        }
                        trans.Commit();
                    }
                }
            }
            catch (Exception ex)
            {
                try { File.Delete(_dbPath); } catch { }
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }

        private void LoadFromSqlite()
        {
            try
            {
                using (var conn = new SqliteConnection($"Data Source={_dbPath}"))
                {
                    conn.Open();
                    var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT word, level FROM jlpt";
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string w = reader.GetString(0);
                            int l = reader.GetInt32(1);
                            _cache[w] = l;
                        }
                    }
                }
            }
            catch { }
        }

        public int GetLevel(string word)
        {
            if (_cache.TryGetValue(word, out int level)) return level;
            return 0;
        }
    }
}