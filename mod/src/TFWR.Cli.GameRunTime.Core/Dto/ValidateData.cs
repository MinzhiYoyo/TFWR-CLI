using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class ValidateError
    {
        public string Message { get; set; }

        public int? Line { get; set; }

        public int? Column { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "message", Message },
                { "line", Line },
                { "column", Column }
            };
        }
    }

    public sealed class ValidateFile
    {
        public string Name { get; set; }

        public bool Ok { get; set; }

        public IList<ValidateError> Errors { get; set; }

        public Dictionary<string, object> ToObject()
        {
            var errors = new List<object>();
            if (Errors != null)
            {
                foreach (var error in Errors)
                {
                    if (error != null)
                    {
                        errors.Add(error.ToObject());
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "name", Name },
                { "ok", Ok },
                { "errors", errors }
            };
        }
    }

    public sealed class ValidateData
    {
        public bool Ok { get; set; }

        public IList<ValidateFile> Files { get; set; }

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
                { "ok", Ok },
                { "files", files }
            };
        }
    }
}
