using System;
using System.Collections.Generic;
using TFWR.Cli.GameRunTime.Core.Files;

namespace TFWR.Cli.GameRunTime.Core.Jobs
{
    public sealed class RunRequest
    {
        public string File { get; set; }

        public double? Speed { get; set; }

        public double? TimeoutSeconds { get; set; }

        public double? GameTimeoutSeconds { get; set; }

        public bool StopOnError { get; set; }
    }

    /// <summary>
    /// Validates the POST /run body. Only the documented fields are read;
    /// unknown fields are ignored so clients can add data without breaking the
    /// bridge.
    /// </summary>
    public static class RunRequestParser
    {
        public static bool TryParse(string body, out RunRequest request, out string errorMessage)
        {
            request = null;
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(body))
            {
                errorMessage = "The /run request body must be a JSON object with a file field.";
                return false;
            }

            object parsed;
            try
            {
                parsed = JsonCodec.Parse(body);
            }
            catch (JsonCodecException exception)
            {
                errorMessage = "The /run request body is not valid JSON: " + exception.Message;
                return false;
            }

            var values = parsed as IDictionary<string, object>;
            if (values == null)
            {
                errorMessage = "The /run request body must be a JSON object.";
                return false;
            }

            object fileValue;
            if (!values.TryGetValue("file", out fileValue))
            {
                errorMessage = "The /run request body requires a file field.";
                return false;
            }

            var file = fileValue as string;
            if (string.IsNullOrWhiteSpace(file))
            {
                errorMessage = "The file field must be a non-empty string.";
                return false;
            }

            file = file.Trim();
            if (!CodeFileName.IsValidPyFileName(file))
            {
                errorMessage = "The file field must be a top-level .py file name without a path.";
                return false;
            }

            if (CodeFileName.IsBuiltins(file))
            {
                errorMessage = "The __builtins__.py file cannot be executed.";
                return false;
            }

            var result = new RunRequest
            {
                File = file
            };

            object speedValue;
            if (values.TryGetValue("speed", out speedValue) && speedValue != null)
            {
                double speed;
                if (!TryReadDouble(speedValue, out speed) || speed <= 0.0)
                {
                    errorMessage = "The speed field must be a positive number when present.";
                    return false;
                }

                result.Speed = speed;
            }

            object timeoutValue;
            if (values.TryGetValue("timeout_s", out timeoutValue) && timeoutValue != null)
            {
                double timeout;
                if (!TryReadDouble(timeoutValue, out timeout) || timeout <= 0.0)
                {
                    errorMessage = "The timeout_s field must be a positive number when present.";
                    return false;
                }

                result.TimeoutSeconds = timeout;
            }

            object gameTimeoutValue;
            if (values.TryGetValue("game_timeout_s", out gameTimeoutValue) && gameTimeoutValue != null)
            {
                double gameTimeout;
                if (!TryReadDouble(gameTimeoutValue, out gameTimeout) || gameTimeout <= 0.0)
                {
                    errorMessage = "The game_timeout_s field must be a positive number when present.";
                    return false;
                }

                result.GameTimeoutSeconds = gameTimeout;
            }

            object stopOnErrorValue;
            if (values.TryGetValue("stop_on_error", out stopOnErrorValue) && stopOnErrorValue != null)
            {
                if (!(stopOnErrorValue is bool))
                {
                    errorMessage = "The stop_on_error field must be a boolean when present.";
                    return false;
                }

                result.StopOnError = (bool)stopOnErrorValue;
            }

            request = result;
            return true;
        }

        private static bool TryReadDouble(object value, out double result)
        {
            result = 0.0;

            if (value is double)
            {
                result = (double)value;
            }
            else if (value is long)
            {
                result = (long)value;
            }
            else if (value is int)
            {
                result = (int)value;
            }
            else
            {
                return false;
            }

            return !double.IsNaN(result) && !double.IsInfinity(result);
        }
    }
}
