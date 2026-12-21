using System.Net.Http;
using System.IO;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure;
using Azure.AI.OpenAI;
using OpenAI.Chat;

namespace FinancePlanner
{
    public class GeminiChatService
    {
        private static readonly HttpClient sHttpClient = new();
        private readonly string mApiKey;
        private string mModel;
        private readonly string mLocalSettingsPath;
        private readonly ChatClient? mAzureChatClient;
        private readonly Action<string>? mStatusCallback;

        public GeminiChatService(Action<string>? statusCallback = null)
        {
            mStatusCallback = statusCallback;
            string mSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            using JsonDocument mSettingsDocument = JsonDocument.Parse(File.ReadAllText(mSettingsPath));
            JsonElement mGeminiSettings = mSettingsDocument.RootElement.GetProperty("Gemini");

            mLocalSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.local.json");
            JsonElement mLocalGeminiSettings = default;
            using JsonDocument? mLocalSettingsDocument = File.Exists(mLocalSettingsPath)
                ? JsonDocument.Parse(File.ReadAllText(mLocalSettingsPath))
                : null;
            if (mLocalSettingsDocument is not null && mLocalSettingsDocument.RootElement.TryGetProperty("Gemini", out JsonElement mLocalSettings))
            {
                mLocalGeminiSettings = mLocalSettings;
            }

            string mConfiguredModel = mGeminiSettings.GetProperty("Model").GetString() ?? "gemini-3-flash";
            if (mLocalGeminiSettings.ValueKind == JsonValueKind.Object && mLocalGeminiSettings.TryGetProperty("Model", out JsonElement mLocalModel))
            {
                mConfiguredModel = mLocalModel.GetString() ?? mConfiguredModel;
            }

            mModel = mConfiguredModel;
            string mConfiguredApiKey = mGeminiSettings.GetProperty("ApiKey").GetString() ?? string.Empty;
            if (mLocalGeminiSettings.ValueKind == JsonValueKind.Object && mLocalGeminiSettings.TryGetProperty("ApiKey", out JsonElement mLocalApiKey))
            {
                mConfiguredApiKey = mLocalApiKey.GetString() ?? mConfiguredApiKey;
            }
            mApiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? mConfiguredApiKey;

            JsonElement mAzureSettings = mSettingsDocument.RootElement.TryGetProperty("AzureOpenAI", out JsonElement mConfiguredAzureSettings)
                ? mConfiguredAzureSettings
                : default;
            if (mLocalGeminiSettings.ValueKind == JsonValueKind.Object && mLocalSettingsDocument!.RootElement.TryGetProperty("AzureOpenAI", out JsonElement mLocalAzureSettings))
            {
                mAzureSettings = mLocalAzureSettings;
            }

            string mAzureEndpoint = GetSettingValue(mAzureSettings, "Endpoint");
            string mAzureDeploymentName = GetSettingValue(mAzureSettings, "DeploymentName");
            string mAzureApiKey = GetSettingValue(mAzureSettings, "ApiKey");
            if (string.IsNullOrWhiteSpace(mAzureApiKey))
            {
                mAzureApiKey = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY") ?? string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(mAzureEndpoint) &&
                !string.IsNullOrWhiteSpace(mAzureDeploymentName) &&
                !string.IsNullOrWhiteSpace(mAzureApiKey))
            {
                AzureOpenAIClient mAzureClient = new(new Uri(mAzureEndpoint), new AzureKeyCredential(mAzureApiKey));
                mAzureChatClient = mAzureClient.GetChatClient(mAzureDeploymentName);
            }

            if (string.IsNullOrWhiteSpace(mApiKey) && mAzureChatClient is null)
            {
                throw new InvalidOperationException(
                    "No AI provider is configured. Set GEMINI_API_KEY or configure Azure OpenAI settings.");
            }
        }

        public async Task<string> GetResponseAsync(string documentText, string instruction)
        {
            string mDocumentContext = documentText;
            string mPrompt = $"You help the user analyze the contents of the supplied financial PDF. Use only the document context when answering questions about it. If the user asks for a sum, inspect every transaction and number in the complete document context before calculating. Apply date ranges and exclusions exactly, show the included and excluded transactions, and provide one final total. Do not estimate, sample, omit, or recalculate from a shortened context.\n\nComplete document context:\n{mDocumentContext}\n\nUser instruction:\n{instruction}";

            if (!string.IsNullOrWhiteSpace(mApiKey))
            {
                ReportStatus("Checking Gemini model availability...");
                Exception? mLastGeminiException = null;
                foreach (string mGeminiModel in await GetGeminiModelsAsync())
                {
                    try
                    {
                        ReportStatus($"Trying Gemini model: {mGeminiModel}");
                        string mResponse = await GetGeminiResponseAsync(mPrompt, mGeminiModel);
                        mModel = mGeminiModel;
                        SavePreferredGeminiModel(mGeminiModel);
                        ReportStatus($"Gemini model succeeded: {mGeminiModel}");
                        return CorrectArithmetic(mResponse, instruction);
                    }
                    catch (Exception mException)
                    {
                        ReportStatus($"Gemini model failed: {mGeminiModel}; trying the next model...");
                        mLastGeminiException = mException;
                    }
                }

                if (mLastGeminiException is not null && mAzureChatClient is null)
                {
                    throw mLastGeminiException;
                }
            }

            if (mAzureChatClient is not null)
            {
                ReportStatus("Trying Azure OpenAI fallback...");
                return await GetAzureResponseAsync(mPrompt);
            }

            throw new InvalidOperationException("No AI provider is available.");
        }

        private void ReportStatus(string status)
        {
            mStatusCallback?.Invoke(status);
        }

        private async Task<IReadOnlyList<string>> GetGeminiModelsAsync()
        {
            List<string> mModels = new();
            string mConfiguredModel = NormalizeModelName(mModel);
            if (!string.IsNullOrWhiteSpace(mConfiguredModel))
            {
                mModels.Add(mConfiguredModel);
            }

            string mModelsEndpoint = $"https://generativelanguage.googleapis.com/v1beta/models?key={Uri.EscapeDataString(mApiKey)}";
            using HttpResponseMessage mResponse = await sHttpClient.GetAsync(mModelsEndpoint);
            if (!mResponse.IsSuccessStatusCode)
            {
                return mModels;
            }

            using JsonDocument mModelsDocument = JsonDocument.Parse(await mResponse.Content.ReadAsStringAsync());
            if (!mModelsDocument.RootElement.TryGetProperty("models", out JsonElement mModelElements))
            {
                return mModels;
            }

            foreach (JsonElement mModelElement in mModelElements.EnumerateArray())
            {
                if (!mModelElement.TryGetProperty("name", out JsonElement mName) ||
                    !mModelElement.TryGetProperty("supportedGenerationMethods", out JsonElement mMethods) ||
                    !mMethods.EnumerateArray().Any(mMethod => mMethod.GetString() == "generateContent"))
                {
                    continue;
                }

                string mModelName = NormalizeModelName(mName.GetString() ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(mModelName) && !mModels.Contains(mModelName, StringComparer.OrdinalIgnoreCase))
                {
                    mModels.Add(mModelName);
                }
            }

            return mModels;
        }

        private async Task<string> GetGeminiResponseAsync(string prompt, string model)
        {
            string mEndpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={Uri.EscapeDataString(mApiKey)}";
            object mRequest = new
            {
                generationConfig = new
                {
                    temperature = 0,
                    topP = 1
                },
                contents = new[]
                {
                    new
                    {
                        parts = new[]
                        {
                            new
                            {
                                text = prompt
                            }
                        }
                    }
                }
            };

            using StringContent mContent = new(
                JsonSerializer.Serialize(mRequest),
                Encoding.UTF8,
                "application/json");
            using HttpResponseMessage mResponse = await sHttpClient.PostAsync(mEndpoint, mContent);
            string mResponseBody = await mResponse.Content.ReadAsStringAsync();

            if (!mResponse.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Gemini request failed ({(int)mResponse.StatusCode}): {mResponseBody}");
            }

            using JsonDocument mResponseDocument = JsonDocument.Parse(mResponseBody);
            JsonElement mText = mResponseDocument.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text");
            return CorrectArithmetic(mText.GetString() ?? "Gemini returned an empty response.", string.Empty);
        }

        private static string CorrectArithmetic(string response, string instruction)
        {
            decimal? transactionTotal = TryCalculateIncludedDebits(response, instruction);
            if (transactionTotal.HasValue)
            {
                return ReplaceFinalTotal(response, transactionTotal.Value);
            }

            Match totalMatch = Regex.Match(
                response,
                @"(?is)(?<calculation>Summing.*?amounts\s*:\s*)(?<expression>.*?)(?<total>\*\*Final\s+Total:\*\*\s*\*\*?[$£€]?\s*[\d,]+(?:\.\d{1,2})?\*\*?)");
            if (!totalMatch.Success)
            {
                return response;
            }

            string expression = totalMatch.Groups["expression"].Value;
            MatchCollection amountMatches = Regex.Matches(
                expression,
                @"(?<![\w.,])(?:[$£€]\s*)?(?<amount>\d{1,3}(?:,\d{3})*(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)(?![\w.,])");
            if (amountMatches.Count == 0)
            {
                return response;
            }

            decimal calculatedTotal = 0;
            foreach (Match amountMatch in amountMatches)
            {
                if (!decimal.TryParse(
                    amountMatch.Groups["amount"].Value.Replace(",", string.Empty),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out decimal amount))
                {
                    return response;
                }

                calculatedTotal += amount;
            }

            return ReplaceFinalTotal(response, calculatedTotal);
        }

        private static decimal? TryCalculateIncludedDebits(string response, string instruction)
        {
            Match sectionMatch = Regex.Match(
                response,
                @"(?is)Included\s+Transactions.*?(?<rows>(?:\r?\n|^).*?)(?:Excluded\s+Transactions|Final\s+Total)");
            if (!sectionMatch.Success)
            {
                return null;
            }

            decimal? excludedAmount = ExtractExcludedAmount(instruction);
            decimal total = 0;
            int rowCount = 0;
            foreach (string row in sectionMatch.Groups["rows"].Value.Split('\n'))
            {
                if (row.Contains("deposit", StringComparison.OrdinalIgnoreCase) ||
                    row.Contains("credit", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Match amountMatch = Regex.Match(
                    row,
                    @"(?<amount>\d{1,3}(?:,\d{3})*(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)\s*(?:\*\*)?\s*$");
                if (!amountMatch.Success ||
                    !decimal.TryParse(amountMatch.Groups["amount"].Value.Replace(",", string.Empty), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount))
                {
                    continue;
                }

                if (excludedAmount.HasValue && amount == excludedAmount.Value)
                {
                    continue;
                }

                total += amount;
                rowCount++;
            }

            return rowCount == 0 ? null : total;
        }

        private static decimal? ExtractExcludedAmount(string instruction)
        {
            Match amountMatch = Regex.Match(instruction, @"(?<![\d,])(?:\d{1,3}(?:,\d{3})+|\d{4,})(?:\.\d{1,2})?(?![\d,])");
            return amountMatch.Success && decimal.TryParse(
                amountMatch.Value.Replace(",", string.Empty),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out decimal amount)
                ? amount
                : null;
        }

        private static string ReplaceFinalTotal(string response, decimal calculatedTotal)
        {
            string correctedTotal = calculatedTotal.ToString("N2", CultureInfo.InvariantCulture);
            Match totalMatch = Regex.Match(
                response,
                @"(?is)(?<label>Final\s+Total\s*:\s*\*?\*?\s*)(?<amount>[$£€]?\s*[\d,]+(?:\.\d{1,2})?)");
            if (!totalMatch.Success)
            {
                return response;
            }

            string correctedResponse = response.Remove(
                totalMatch.Groups["amount"].Index,
                totalMatch.Groups["amount"].Length);
            return correctedResponse.Insert(
                totalMatch.Groups["amount"].Index,
                correctedTotal);
        }

        private static string NormalizeModelName(string modelName)
        {
            return modelName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                ? modelName["models/".Length..]
                : modelName;
        }

        private void SavePreferredGeminiModel(string model)
        {
            try
            {
                if (!File.Exists(mLocalSettingsPath))
                {
                    return;
                }

                JsonObject? mSettings = JsonNode.Parse(File.ReadAllText(mLocalSettingsPath)) as JsonObject;
                JsonObject mGeminiSettings = mSettings?["Gemini"] as JsonObject ?? new JsonObject();
                mGeminiSettings["Model"] = model;
                if (mSettings is null)
                {
                    mSettings = new JsonObject();
                }

                mSettings["Gemini"] = mGeminiSettings;
                File.WriteAllText(mLocalSettingsPath, mSettings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (IOException)
            {
                // A read-only or locked local settings file must not discard a successful response.
            }
            catch (JsonException)
            {
                // Invalid optional local settings must not discard a successful response.
            }
        }

        private async Task<string> GetAzureResponseAsync(string prompt)
        {
            List<ChatMessage> mMessages =
            [
                new SystemChatMessage("You help the user analyze the supplied financial PDF."),
                new UserChatMessage(prompt)
            ];
            ChatCompletion mCompletion = await mAzureChatClient!.CompleteChatAsync(mMessages);
            return mCompletion.Content.Count > 0
                ? mCompletion.Content[0].Text
                : "Azure OpenAI returned an empty response.";
        }

        private static string GetSettingValue(JsonElement settings, string propertyName)
        {
            return settings.ValueKind == JsonValueKind.Object &&
                settings.TryGetProperty(propertyName, out JsonElement mValue)
                ? mValue.GetString() ?? string.Empty
                : string.Empty;
        }
    }
}