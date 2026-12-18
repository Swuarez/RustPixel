using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using RustPixel.Core;

namespace RustPixel.Services
{
    // ========================================================================
    // Real quote lookup for the Stocks widget.
    //
    // Prices come from Yahoo Finance's public chart endpoint: free, no account,
    // no key. Every failure path leaves the widget showing "—" plus one plain
    // sentence, so an offline PC never shows a guessed number.
    //
    // High and low targets fire one Windows notification per crossing, and stay
    // quiet until the price crosses back.
    // ========================================================================
    public sealed class StockQuote
    {
        public string Symbol { get; init; } = "";
        public double Price { get; init; }
        public double PreviousClose { get; init; }
        public bool Valid { get; init; }
        public string Currency { get; init; } = "";
        public long UpdatedMs { get; init; }
        public List<double> Spark { get; init; } = new();

        public double ChangePercent =>
            Valid && PreviousClose > 0.0001 ? (Price - PreviousClose) / PreviousClose * 100.0 : 0.0;
    }

    // A symbol and the two prices the user wants to hear about. 0 means "no target".
    public sealed class StockTarget
    {
        public string Symbol { get; set; } = "";
        public double HighTarget { get; set; }
        public double LowTarget { get; set; }
    }

    // Armed means the price is still on the other side of the target, so the next
    // crossing may fire. A crossing disarms it until the price comes back.
    public sealed class StockAlertState
    {
        public bool HighArmed { get; set; } = true;
        public bool LowArmed { get; set; } = true;
    }

    public static class StockQuotes
    {
        public const string SourceName = "Yahoo Finance";
        public const string SourceNote = "Prices come from Yahoo Finance. It is free and needs no account or key.";

        private static readonly object Sync = new();
        private static readonly Dictionary<string, StockQuote> _quotes = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, StockAlertState> _alertState = new(StringComparer.OrdinalIgnoreCase);
        private static long _lastRefreshMs;
        private static long _lastAttemptMs;
        private static bool _refreshInFlight;
        private static string _lastError = "";

        public static string LastError { get { lock (Sync) return _lastError; } }
        public static long LastUpdateMs => _lastRefreshMs;

        public static bool TryGet(string symbol, out StockQuote quote)
        {
            lock (Sync) return _quotes.TryGetValue(symbol ?? "", out quote);
        }

        public static long UpdatedAt(string symbol)
        {
            lock (Sync) return _quotes.TryGetValue(symbol ?? "", out StockQuote q) && q != null ? q.UpdatedMs : 0;
        }

        public static bool IsStale => _lastRefreshMs == 0 || Environment.TickCount64 - _lastRefreshMs > 300_000;

        // Fire-and-forget refresh; never blocks the render thread.
        public static void Refresh(IReadOnlyList<string> symbols, GlobalAppState state = null)
        {
            if (symbols == null || symbols.Count == 0) return;
            lock (Sync)
            {
                if (_refreshInFlight) return;
                if (Environment.TickCount64 - _lastAttemptMs < 55_000) return;
                _refreshInFlight = true;
                _lastAttemptMs = Environment.TickCount64;
            }

            _ = Task.Run(async () =>
            {
                bool anyOk = false;
                string error = "";
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) RustPixel/1.0");
                    foreach (string raw in symbols)
                    {
                        string symbol = (raw ?? "").Trim();
                        if (symbol.Length == 0) continue;
                        StockQuote quote = await FetchAsync(http, symbol).ConfigureAwait(false);
                        if (quote == null) continue;
                        anyOk = true;
                        lock (Sync) _quotes[symbol] = quote;
                        if (state != null) NotifyTargets(state, quote);
                    }
                    lock (Sync)
                    {
                        if (anyOk) { _lastRefreshMs = Environment.TickCount64; _lastError = ""; }
                        else _lastError = error = "no answer";
                    }
                }
                catch (Exception ex)
                {
                    lock (Sync) _lastError = error = ex.GetType().Name;
                }
                finally
                {
                    lock (Sync) _refreshInFlight = false;
                }
                if (state != null) WindowsSystemHooks.RequestUiWake();
            });
        }

        private static async Task<StockQuote> FetchAsync(HttpClient http, string symbol)
        {
            try
            {
                string url = "https://query1.finance.yahoo.com/v8/finance/chart/" +
                             Uri.EscapeDataString(symbol) + "?range=1d&interval=5m";
                string json = await http.GetStringAsync(url).ConfigureAwait(false);
                return ParseChart(json, symbol);
            }
            catch
            {
                return null;
            }
        }

        // Public and pure so `--stocks-test` can feed a fake reply.
        public static StockQuote ParseChart(string json, string symbol)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("chart", out JsonElement chart) ||
                !chart.TryGetProperty("result", out JsonElement result) ||
                result.ValueKind != JsonValueKind.Array || result.GetArrayLength() == 0)
                return null;

            JsonElement first = result[0];
            if (!first.TryGetProperty("meta", out JsonElement meta)) return null;
            double price = meta.TryGetProperty("regularMarketPrice", out JsonElement p) ? p.GetDouble() : 0.0;
            double prev = meta.TryGetProperty("chartPreviousClose", out JsonElement c) ? c.GetDouble()
                        : (meta.TryGetProperty("previousClose", out JsonElement c2) ? c2.GetDouble() : 0.0);
            string currency = meta.TryGetProperty("currency", out JsonElement cu) ? cu.GetString() ?? "" : "";
            if (price <= 0.0) return null;

            var spark = new List<double>();
            if (first.TryGetProperty("indicators", out JsonElement ind) &&
                ind.TryGetProperty("quote", out JsonElement qarr) &&
                qarr.ValueKind == JsonValueKind.Array && qarr.GetArrayLength() > 0 &&
                qarr[0].TryGetProperty("close", out JsonElement closes) &&
                closes.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement v in closes.EnumerateArray())
                {
                    if (v.ValueKind == JsonValueKind.Number) spark.Add(v.GetDouble());
                }
                if (spark.Count > 48) spark.RemoveRange(0, spark.Count - 48);
            }

            return new StockQuote
            {
                Symbol = (symbol ?? "").ToUpperInvariant(),
                Price = price,
                PreviousClose = prev,
                Currency = currency,
                Valid = true,
                UpdatedMs = Environment.TickCount64,
                Spark = spark
            };
        }

        // One notification per crossing. The high stays quiet until the price drops
        // back under it, and the low until the price rises back over it.
        public static List<string> EvaluateTargets(StockTarget target, double price, StockAlertState state)
        {
            var fired = new List<string>();
            if (target == null || state == null || price <= 0.0) return fired;

            if (target.HighTarget > 0.0)
            {
                if (price >= target.HighTarget)
                {
                    if (state.HighArmed)
                    {
                        state.HighArmed = false;
                        fired.Add("high");
                    }
                }
                else state.HighArmed = true;
            }

            if (target.LowTarget > 0.0)
            {
                if (price <= target.LowTarget)
                {
                    if (state.LowArmed)
                    {
                        state.LowArmed = false;
                        fired.Add("low");
                    }
                }
                else state.LowArmed = true;
            }
            return fired;
        }

        private static void NotifyTargets(GlobalAppState state, StockQuote quote)
        {
            StockTarget target = null;
            var list = state.Settings.StockTargets;
            if (list != null)
            {
                foreach (var t in list)
                {
                    if (t != null && string.Equals((t.Symbol ?? "").Trim(), quote.Symbol, StringComparison.OrdinalIgnoreCase))
                    {
                        target = t;
                        break;
                    }
                }
            }
            if (target == null || (target.HighTarget <= 0 && target.LowTarget <= 0)) return;

            StockAlertState alerts;
            lock (Sync)
            {
                if (!_alertState.TryGetValue(quote.Symbol, out alerts))
                {
                    alerts = new StockAlertState();
                    _alertState[quote.Symbol] = alerts;
                }
            }
            lock (alerts)
            {
                foreach (string hit in EvaluateTargets(target, quote.Price, alerts))
                {
                    bool high = hit == "high";
                    double level = high ? target.HighTarget : target.LowTarget;
                    WindowsSystemHooks.PushNotification(
                        state,
                        "Stocks",
                        $"{quote.Symbol} {(high ? "reached your high" : "reached your low")}",
                        $"{FormatPrice(quote)} · target {level.ToString(level >= 1000 ? "N0" : "0.00", CultureInfo.InvariantCulture)}",
                        high ? System.Drawing.Color.FromArgb(255, 120, 220, 150) : System.Drawing.Color.FromArgb(255, 255, 105, 97),
                        processId: 0,
                        showNotchToast: true);
                }
            }
        }

        public static string FormatPrice(StockQuote quote)
        {
            if (quote == null || !quote.Valid) return "\u2014";
            string number = quote.Price >= 1000.0
                ? quote.Price.ToString("N0", CultureInfo.InvariantCulture)
                : quote.Price.ToString("0.00", CultureInfo.InvariantCulture);
            return quote.Currency == "USD" || quote.Currency.Length == 0 ? "$" + number : number;
        }

        public static string FormatChange(StockQuote quote)
        {
            if (quote == null || !quote.Valid) return "";
            double c = quote.ChangePercent;
            return (c >= 0 ? "+" : "") + c.ToString("0.00", CultureInfo.InvariantCulture) + "%";
        }

        // Plain words for the settings page and the widget. Old prices and a down
        // source are named, never hidden.
        public static string StatusLine(long updatedMs, long nowMs, bool haveQuotes, string error)
        {
            bool down = !string.IsNullOrWhiteSpace(error);
            if (updatedMs <= 0)
                return down ? "The price source is down. Prices will come back when it answers."
                            : "Waiting for the first price.";
            long age = Math.Max(0, nowMs - updatedMs);
            string ago = AgeText(age);
            if (down && age > 120_000) return "The price source is down. Last update " + ago + " ago.";
            if (age > 300_000) return "Prices are old. Last update " + ago + " ago.";
            if (!haveQuotes) return "No price yet for these symbols.";
            return "Updated " + ago + " ago.";
        }

        public static string AgeText(long ms)
        {
            long sec = ms / 1000;
            if (sec < 60) return Math.Max(1, sec) + " s";
            long min = sec / 60;
            if (min < 60) return min + " min";
            long hours = min / 60;
            return hours + " h";
        }
    }
}
