using Newtonsoft.Json;
using NotepadBasedCalculator.Api;
using System;
using System.Collections.Generic;
using System.Composition;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace NotepadBasedCalculator.Core.Core
{
    // TODO: Instead of mocking CurrencyService, we should create a new service for LoadLatestRatesAsync
    // and mock it.
    [Export(typeof(ICurrencyService))]
    public /*sealed // Don't make it sealed or Moq won't work*/ class CurrencyService : ICurrencyService
    {
        // European Central Bank reference rates, hosted by https://allratestoday.com (no API key)
        private const string LatestRatesUrl = "https://allratestoday.com/api/compat/exchangerate-host/latest?base=USD";
        private const string BaseCurrency = "USD";

        private readonly DisposableSempahore _disposableSempahore = new();

        private DateTime _lastUpdate = DateTime.MinValue;
        private Dictionary<string, double>? _isoCurrencyRates;

        [ImportingConstructor]
        public CurrencyService()
        {
            LoadLatestRatesAsync().ForgetSafely();
        }

        public async Task<double?> ConvertCurrencyAsync(string fromCurrencyIso, double value, string toCurrencyIso)
        {
            if (string.IsNullOrWhiteSpace(fromCurrencyIso))
            {
                fromCurrencyIso = BaseCurrency;
            }

            if (string.IsNullOrWhiteSpace(toCurrencyIso))
            {
                toCurrencyIso = BaseCurrency;
            }

            Dictionary<string, double>? isoCurrencyRates
                = await LoadLatestRatesAsync().ConfigureAwait(false);

            if (isoCurrencyRates is null
                || !isoCurrencyRates.TryGetValue(fromCurrencyIso, out double fromRate)
                || !isoCurrencyRates.TryGetValue(toCurrencyIso, out double toRate))
            {
                return null;
            }

            if (string.Equals(BaseCurrency, fromCurrencyIso, StringComparison.OrdinalIgnoreCase))
            {
                return fromRate * toRate * value;
            }

            return toRate / fromRate * value;
        }

        // Internal for unit tests
        public virtual async Task<Dictionary<string, double>?> LoadLatestRatesAsync()
        {
            using (await _disposableSempahore.WaitAsync(CancellationToken.None))
            {
                if (_lastUpdate >= DateTime.Now - TimeSpan.FromHours(1) && _isoCurrencyRates is not null)
                {
                    return _isoCurrencyRates;
                }

                try
                {
                    await TaskScheduler.Default;

                    using var httpClient = new HttpClient();
                    string jsonResult = await httpClient.GetStringAsync(string.Format(LatestRatesUrl)).ConfigureAwait(false);
                    LatestRatesResult? latestRatesResult = JsonConvert.DeserializeObject<LatestRatesResult>(jsonResult);

                    if (latestRatesResult is not null
                        && latestRatesResult.Success.HasValue && latestRatesResult.Success.Value
                        && latestRatesResult.Rates is not null)
                    {
                        _lastUpdate = DateTime.Now;
                        _isoCurrencyRates = AddBaseCurrency(latestRatesResult.Rates);
                        return _isoCurrencyRates;
                    }

                    // Failed.
                }
                catch
                {
                    // Ignore. Could fail for multiple reasons including no internet connection.
                }

                // TODO: Should we tell the user that rates may not be up to date?
                _lastUpdate = DateTime.MinValue;
                _isoCurrencyRates = AddBaseCurrency(LoadEmbeddedExchangeRates()?.Rates);
                return _isoCurrencyRates;
            }
        }

        // The API leaves the base currency out of the rates.
        private static Dictionary<string, double>? AddBaseCurrency(Dictionary<string, double>? rates)
        {
            if (rates is not null)
            {
                rates[BaseCurrency] = 1;
            }

            return rates;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static LatestRatesResult? LoadEmbeddedExchangeRates()
        {
            var assembly = Assembly.GetExecutingAssembly();

            using Stream? embeddedResourceStream = assembly.GetManifestResourceStream("NotepadBasedCalculator.Core.Assets.defaultExchangeRates.json");
            if (embeddedResourceStream is null)
            {
                throw new Exception("Unable to find the defaultExchangeRates file.");
            }

            using var textStreamReader = new StreamReader(embeddedResourceStream);

            return JsonConvert.DeserializeObject<LatestRatesResult>(textStreamReader.ReadToEnd());
        }

        private sealed class LatestRatesResult
        {
            [JsonProperty("base", NullValueHandling = NullValueHandling.Ignore)]
            public string? Base { get; set; }

            [JsonProperty("date", NullValueHandling = NullValueHandling.Ignore)]
            public string? Date { get; set; }

            [JsonProperty("rates", NullValueHandling = NullValueHandling.Ignore)]
            public Dictionary<string, double>? Rates { get; set; }

            [JsonProperty("success", NullValueHandling = NullValueHandling.Ignore)]
            public bool? Success { get; set; }
        }
    }
}
