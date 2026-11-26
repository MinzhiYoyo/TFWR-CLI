using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TFWR.Cli.GameRunTime.Core.Files;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class FileContent
    {
        public const string LiveSource = "live";

        public string Name { get; set; }

        public string Content { get; set; }

        public string Md5 { get; set; }

        public string Source { get; set; }

        public bool WindowOpen { get; set; }

        public bool Running { get; set; }

        public bool Readonly { get; set; }

        public static FileContent CreateLive(string name, string content, bool running)
        {
            if (!CodeFileName.IsValidPyFileName(name))
            {
                throw new ArgumentException(
                    "The file name must be a top-level .py file name without path separators.",
                    "name");
            }

            if (content == null)
            {
                throw new ArgumentNullException("content");
            }

            return new FileContent
            {
                Name = name,
                Content = content,
                Md5 = ComputeMd5(content),
                Source = LiveSource,
                WindowOpen = true,
                Running = running,
                Readonly = CodeFileName.IsBuiltins(name)
            };
        }

        public static string ComputeMd5(string content)
        {
            if (content == null)
            {
                throw new ArgumentNullException("content");
            }

            using (var md5 = MD5.Create())
            {
                var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(content));
                var builder = new StringBuilder(hash.Length * 2);
                foreach (var value in hash)
                {
                    builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
                }

                return builder.ToString();
            }
        }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "content", Content },
                { "md5", Md5 },
                { "source", Source },
                { "window_open", WindowOpen },
                { "running", Running },
                { "readonly", Readonly }
            };
        }
    }
}
