using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// One parsed status line from the bridge. FluidX3D's own console thread prints
    /// progress with carriage returns, so bridge lines are matched anywhere in the
    /// stream rather than anchored to the start of a line.
    /// </summary>
    internal sealed class FluidX3dStatus
    {
        public enum StatusKind
        {
            None = 0,
            Ready = 1,
            Step = 2,
            Done = 3,
            Warning = 4,
            Error = 5,
        }

        public StatusKind Kind { get; private set; }
        public long Step { get; private set; }
        public double Time { get; private set; }
        public double Mlups { get; private set; }
        public double MaxSpeed { get; private set; }
        public int Frames { get; private set; }
        public long CellCount { get; private set; }
        public double CellSize { get; private set; }
        public double TimeStep { get; private set; }
        public double Tau { get; private set; }
        public string Message { get; private set; }

        private static readonly Regex Marker = new Regex(
            @"AEROGH\s+(READY|STEP|DONE|WARNING|ERROR)\b(?<body>.*)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex KeyValue = new Regex(
            @"(?<key>[a-z_]+)=(?<value>[^\s]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static bool TryParse(string line, out FluidX3dStatus status)
        {
            status = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var match = Marker.Match(line);
            if (!match.Success)
                return false;

            var parsed = new FluidX3dStatus
            {
                Kind = KindFrom(match.Groups[1].Value),
            };

            var body = match.Groups["body"].Value ?? string.Empty;

            foreach (Match pair in KeyValue.Matches(body))
            {
                var key = pair.Groups["key"].Value;
                var raw = pair.Groups["value"].Value;

                switch (key)
                {
                    case "step": parsed.Step = ParseLong(raw); break;
                    case "time": parsed.Time = ParseDouble(raw); break;
                    case "mlups": parsed.Mlups = ParseDouble(raw); break;
                    case "umax": parsed.MaxSpeed = ParseDouble(raw); break;
                    case "frames": parsed.Frames = (int)ParseLong(raw); break;
                    case "cells": parsed.CellCount = ParseLong(raw); break;
                    case "dx": parsed.CellSize = ParseDouble(raw); break;
                    case "dt": parsed.TimeStep = ParseDouble(raw); break;
                    case "tau": parsed.Tau = ParseDouble(raw); break;
                }
            }

            if (parsed.Kind == StatusKind.Error || parsed.Kind == StatusKind.Warning)
            {
                var messageIndex = body.IndexOf("message=", StringComparison.OrdinalIgnoreCase);
                parsed.Message = messageIndex >= 0
                    ? body.Substring(messageIndex + "message=".Length).Trim()
                    : body.Trim();
            }

            status = parsed;
            return true;
        }

        private static StatusKind KindFrom(string token)
        {
            switch (token.ToUpperInvariant())
            {
                case "READY": return StatusKind.Ready;
                case "STEP": return StatusKind.Step;
                case "DONE": return StatusKind.Done;
                case "WARNING": return StatusKind.Warning;
                case "ERROR": return StatusKind.Error;
                default: return StatusKind.None;
            }
        }

        private static double ParseDouble(string raw)
            => double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0.0;

        private static long ParseLong(string raw)
            => long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0L;

        public string ToDisplayString()
        {
            switch (Kind)
            {
                case StatusKind.Ready:
                    return $"Solving {CellCount:N0} cells";
                case StatusKind.Step:
                    return $"t={Time:0.##}s  {Mlups:0} MLUPs  u_max {MaxSpeed:0.#} m/s";
                case StatusKind.Done:
                    return $"Finished at t={Time:0.##}s";
                default:
                    return Message ?? Kind.ToString();
            }
        }
    }
}
