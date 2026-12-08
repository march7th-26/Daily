using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace DailyTodo
{
    public class JournalEntry
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ModifiedAt { get; set; }
    }

    public class JournalData
    {
        public string Draft { get; set; }
        public List<JournalEntry> Entries { get; set; }
        public JournalData()
        {
            Draft = "";
            Entries = new List<JournalEntry>();
        }
    }

    public class JournalStore
    {
        public string FilePath { get; private set; }
        public JournalData Data { get; private set; }
        public bool Unreadable { get; private set; }
        public string Error { get; private set; }

        public JournalStore(string path)
        {
            FilePath = path;
            Data = new JournalData();
            if (!File.Exists(path)) return;
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using (var reader = XmlReader.Create(path, settings))
                    Data = (JournalData)new XmlSerializer(typeof(JournalData)).Deserialize(reader);
                if (Data == null) throw new InvalidDataException("Invalid journal data");
                if (Data.Draft == null) Data.Draft = "";
                if (Data.Entries == null) Data.Entries = new List<JournalEntry>();
                if (Data.Entries.Any(e => e == null || string.IsNullOrWhiteSpace(e.Id) || e.Text == null)
                    || Data.Entries.Select(e => e.Id).Distinct().Count() != Data.Entries.Count)
                    throw new InvalidDataException("Invalid journal data");
            }
            catch (Exception ex)
            {
                if (!(ex is InvalidOperationException || ex is XmlException || ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)) throw;
                Unreadable = true;
                Error = "无法读取速记，原文件不会被覆盖。\n" + ex.Message;
                Data = new JournalData();
            }
        }

        public bool Archive()
        {
            string text = (Data.Draft ?? "").Trim();
            if (text.Length == 0) return false;
            var now = DateTime.UtcNow;
            Data.Entries.Insert(0, new JournalEntry { Id = Guid.NewGuid().ToString("N"), Text = text, CreatedAt = now, ModifiedAt = now });
            Data.Draft = "";
            return Save();
        }

        public bool Edit(string id, string text)
        {
            string clean = (text ?? "").Trim();
            var entry = Data.Entries.Find(e => e.Id == id);
            if (entry == null || clean.Length == 0) return false;
            entry.Text = clean;
            entry.ModifiedAt = DateTime.UtcNow;
            return Save();
        }

        public bool Delete(string id)
        {
            if (Data.Entries.RemoveAll(e => e.Id == id) == 0) return false;
            return Save();
        }

        public bool Save()
        {
            if (Unreadable) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string temp = FilePath + ".tmp";
                try
                {
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        new XmlSerializer(typeof(JournalData)).Serialize(stream, Data);
                        stream.Flush(true);
                    }
                    if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak");
                    else File.Move(temp, FilePath);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                Error = null;
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)) throw;
                Error = "速记保存失败，内容已保留在当前窗口，请重试。\n" + ex.Message;
                return false;
            }
        }
    }
}
