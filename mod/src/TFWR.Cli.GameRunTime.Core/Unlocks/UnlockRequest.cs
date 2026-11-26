using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Unlocks
{
    public sealed class UnlockRequest
    {
        public string Name { get; set; }

        public int Count { get; set; }

        public bool DryRun { get; set; }
    }

    public sealed class UnlockRequestParseResult
    {
        private UnlockRequestParseResult()
        {
        }

        public UnlockRequest Request { get; private set; }

        public string ErrorCode { get; private set; }

        public string ErrorMessage { get; private set; }

        public bool IsBadRequest { get; private set; }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }

        public static UnlockRequestParseResult Success(UnlockRequest request)
        {
            return new UnlockRequestParseResult { Request = request };
        }

        public static UnlockRequestParseResult BadRequest(string message)
        {
            return new UnlockRequestParseResult
            {
                ErrorCode = "invalid_argument",
                ErrorMessage = message,
                IsBadRequest = true
            };
        }

        public static UnlockRequestParseResult InvalidArgument(string message)
        {
            return new UnlockRequestParseResult
            {
                ErrorCode = "invalid_argument",
                ErrorMessage = message,
                IsBadRequest = false
            };
        }
    }

    /// <summary>
    /// Validates the POST /unlock body. Unknown fields are ignored so clients can
    /// add data without breaking the bridge. Body shape and type errors are
    /// protocol errors (HTTP 400); an out-of-range count is a business
    /// invalid_argument response.
    /// </summary>
    public static class UnlockRequestParser
    {
        public const int MinCount = 1;
        public const int MaxCount = 100;

        public static UnlockRequestParseResult Parse(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return UnlockRequestParseResult.BadRequest(
                    "The /unlock request body must be a JSON object with a name field.");
            }

            object parsed;
            try
            {
                parsed = JsonCodec.Parse(body);
            }
            catch (JsonCodecException exception)
            {
                return UnlockRequestParseResult.BadRequest(
                    "The /unlock request body is not valid JSON: " + exception.Message);
            }

            var values = parsed as IDictionary<string, object>;
            if (values == null)
            {
                return UnlockRequestParseResult.BadRequest(
                    "The /unlock request body must be a JSON object.");
            }

            object nameValue;
            if (!values.TryGetValue("name", out nameValue))
            {
                return UnlockRequestParseResult.BadRequest(
                    "The /unlock request body requires a name field.");
            }

            var name = nameValue as string;
            if (name == null || name.Trim().Length == 0)
            {
                return UnlockRequestParseResult.BadRequest(
                    "The name field must be a non-empty string.");
            }

            var request = new UnlockRequest
            {
                Name = name.Trim(),
                Count = 1,
                DryRun = false
            };

            object countValue;
            if (values.TryGetValue("count", out countValue) && countValue != null)
            {
                int count;
                var countStatus = ReadCount(countValue, out count);
                if (countStatus == CountReadStatus.InvalidType)
                {
                    return UnlockRequestParseResult.BadRequest(
                        "The count field must be a JSON number when present.");
                }

                if (countStatus == CountReadStatus.InvalidValue)
                {
                    return UnlockRequestParseResult.InvalidArgument(
                        "The count field must be an integer between " +
                        MinCount + " and " + MaxCount + ".");
                }

                request.Count = count;
            }

            object dryRunValue;
            if (values.TryGetValue("dry_run", out dryRunValue) && dryRunValue != null)
            {
                if (!(dryRunValue is bool))
                {
                    return UnlockRequestParseResult.BadRequest(
                        "The dry_run field must be a boolean when present.");
                }

                request.DryRun = (bool)dryRunValue;
            }

            return UnlockRequestParseResult.Success(request);
        }

        private enum CountReadStatus
        {
            Valid,
            InvalidValue,
            InvalidType
        }

        private static CountReadStatus ReadCount(object value, out int count)
        {
            count = 0;

            if (value is long)
            {
                var number = (long)value;
                if (number < MinCount || number > MaxCount)
                {
                    return CountReadStatus.InvalidValue;
                }

                count = (int)number;
                return CountReadStatus.Valid;
            }

            if (value is int)
            {
                var number = (int)value;
                if (number < MinCount || number > MaxCount)
                {
                    return CountReadStatus.InvalidValue;
                }

                count = number;
                return CountReadStatus.Valid;
            }

            if (value is double)
            {
                var number = (double)value;
                if (double.IsNaN(number) || double.IsInfinity(number) ||
                    Math.Truncate(number) != number ||
                    number < MinCount || number > MaxCount)
                {
                    return CountReadStatus.InvalidValue;
                }

                count = (int)number;
                return CountReadStatus.Valid;
            }

            return CountReadStatus.InvalidType;
        }
    }
}
