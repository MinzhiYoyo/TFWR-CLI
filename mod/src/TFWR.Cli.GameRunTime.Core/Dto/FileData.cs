using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class FileMetadata
    {
        public string Name { get; set; }

        public long Size { get; set; }

        public DateTimeOffset Mtime { get; set; }

        public string Md5 { get; set; }

        public bool WindowOpen { get; set; }

        public bool Running { get; set; }

        public bool Readonly { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "size", Size },
                { "mtime", Mtime },
                { "md5", Md5 },
                { "window_open", WindowOpen },
                { "running", Running },
                { "readonly", Readonly }
            };
        }
    }

    public sealed class FilesData
    {
        public string SaveDir { get; set; }

        public IList<FileMetadata> Files { get; set; }

        public Dictionary<string, object> ToObject()
        {
            var files = new List<object>();
            if (Files != null)
            {
                foreach (var file in Files)
                {
                    if (file != null)
                    {
                        files.Add(file.ToObject());
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "save_dir", SaveDir },
                { "files", files }
            };
        }
    }

    public sealed class RefreshData
    {
        public int Refreshed { get; set; }

        public int Opened { get; set; }

        public int Updated { get; set; }

        public int Closed { get; set; }

        public IList<WarningInfo> Warnings { get; set; }

        public Dictionary<string, object> ToObject()
        {
            var warnings = new List<object>();
            if (Warnings != null)
            {
                foreach (var warning in Warnings)
                {
                    if (warning != null)
                    {
                        warnings.Add(warning.ToObject());
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "refreshed", Refreshed },
                { "opened", Opened },
                { "updated", Updated },
                { "closed", Closed },
                { "warnings", warnings }
            };
        }
    }
}
