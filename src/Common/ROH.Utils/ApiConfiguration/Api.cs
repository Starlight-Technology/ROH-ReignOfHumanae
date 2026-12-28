//-----------------------------------------------------------------------
// <copyright file="Api.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------

// Ignore Spelling: Api Utils

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using static ROH.Utils.ApiConfiguration.ApiConfigReader;

namespace ROH.Utils.ApiConfiguration
{
    public class Api
    {
        private static readonly HttpClient _streamingHttpClient = new HttpClient();
        private static readonly ApiConfigReader _apiConfig = new ApiConfigReader();
        public static readonly Dictionary<ApiUrl, Uri> _apiUrl = _apiConfig.GetApiUrl();
        private static readonly Dictionary<Services, Uri> _servicesUrl = new Dictionary<Services, Uri>
        {
            #region VERSION
            { Services.GetCurrentVersion, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Version), "GetCurrentVersion") },
            { Services.CreateNewVersion, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Version), "CreateNewVersion") },
            {
                Services.GetAllVersionsPaginated,
                new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Version), "GetAllVersionsPaginated")
            },
            {
                Services.GetAllReleasedVersionsPaginated,
                new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Version), "GetAllReleasedVersionsPaginated")
            },
            { Services.GetVersionDetails, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Version), "GetVersionDetails") },
            { Services.ReleaseVersion, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Version), "ReleaseVersion") },
            #endregion VERSION

            #region FILES
            { Services.UploadVersionFile, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.VersionFile), "UploadFile") },
            {
                Services.GetAllVersionFiles,
                new Uri(_apiUrl.GetValueOrDefault(ApiUrl.VersionFile), "GetAllVersionFiles")
            },
            { Services.DownloadFile, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.VersionFile), "DownloadFile") },
            { Services.DownloadFileRaw, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.VersionFile), "DownloadFileRaw") },
            { Services.UploadBuildZip, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.VersionFile), "UploadBuildZip") },
            {
                Services.ConfirmBuildUpload,
                new Uri(_apiUrl.GetValueOrDefault(ApiUrl.VersionFile), "ConfirmBuildUpload")
            },
            #endregion FILES

            #region ACCOUNT
            { Services.CreateNewUser, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Account), "CreateNewUser") },
            { Services.FindUserByEmail, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Account), "FindUserByEmail") },
            { Services.FindUserByUserName, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Account), "FindUserByUserName") },
            { Services.GetUserByGuid, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Account), "GetUserByGuid") },
            {
                Services.GetAccountByUserGuid,
                new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Account), "GetAccountByUserGuid")
            },
            { Services.UpdateAccount, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Account), "UpdateAccount") },
            #endregion ACCOUNT

            #region LOGIN
            { Services.Login, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Login), "Login") },
            #endregion LOGIN

            #region LOG
            { Services.Log, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Login), "Log") },
            #endregion LOG

            #region PLAYER
            { Services.CreateCharacter, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Player), "CreateCharacter") },
            { Services.GetAccountCaracters, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Player), "GetAccountCaracters") },
            { Services.GetCharacter, new Uri(_apiUrl.GetValueOrDefault(ApiUrl.Player), "GetCharacter") },
            #endregion PLAYER
        };

        private static bool IsSimpleType(JTokenType type) => (type == JTokenType.String) ||
            (type == JTokenType.Integer) ||
            (type == JTokenType.Float) ||
            (type == JTokenType.Boolean) ||
            (type == JTokenType.Date) ||
            (type == JTokenType.Guid);

        public async Task<string> DeleteAsync<T>(
            Services service,
            T parametersObject,
            CancellationToken cancellationToken = default)
        {
            HttpClientHandler handler = new HttpClientHandler();
#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (httpRequestMessage, cert, cetChain, policyErrors) => true;
#endif
            using HttpClient client = new HttpClient(handler);

            string param = string.Empty;

            if (!Equals(parametersObject, default(T)))
            {
                param = GetParams(parametersObject!);
            }

            HttpResponseMessage response = await client.DeleteAsync(
                $"{_servicesUrl.GetValueOrDefault(service)}{param}",
                cancellationToken)
                .ConfigureAwait(true);

            return await response.Content.ReadAsStringAsync().ConfigureAwait(true);
        }

        public async Task<string> GetAsync<T>(
            Services service,
            T parametersObject,
            CancellationToken cancellationToken = default,
            string? authorizationHeader = null)

        {
            HttpClientHandler handler = new HttpClientHandler();
#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (httpRequestMessage, cert, cetChain, policyErrors) => true;
#endif
            using HttpClient client = new HttpClient(handler);
            AddAuthorization(client, authorizationHeader);
            string param = string.Empty;

            if (!Equals(parametersObject, default(T)))
            {
                param = GetParams(parametersObject!);
            }

            HttpResponseMessage response = await client.GetAsync(
                $"{_servicesUrl.GetValueOrDefault(service)}{param}",
                cancellationToken)
                .ConfigureAwait(true);

            return await response.Content.ReadAsStringAsync().ConfigureAwait(true);
        }

        public string GetParams(object parametersObject)
        {
            if (parametersObject == null)
            {
                return string.Empty;
            }

            string json = JsonConvert.SerializeObject(parametersObject);
            JObject jObject = JObject.Parse(json);

            StringBuilder parameters = new StringBuilder();

            foreach (JProperty property in jObject.Properties())
            {
                JToken value = property.Value;
                if ((value != null) && IsSimpleType(value.Type))
                {
                    string encodedValue = Uri.EscapeDataString(value.ToString());
                    _ = parameters.Append((parameters.Length == 0) ? "?" : "&");
                    _ = parameters.Append($"{property.Name}={encodedValue}");
                }
                else
                {
                    throw new InvalidOperationException("Can't convert object to query string.");
                }
            }

            return parameters.ToString();
        }

        public async Task<string> PostAsync(
            Services service,
            object objectToSend,
            CancellationToken cancellationToken = default,
            string? authorizationHeader = null)
        {
            HttpClientHandler handler = new HttpClientHandler();
#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (httpRequestMessage, cert, cetChain, policyErrors) => true;
#endif
            using HttpClient client = new HttpClient(handler);
            if (service == Services.UploadVersionFile || service == Services.ConfirmBuildUpload)
                client.Timeout = BuildTransfer.Timeout;
            AddAuthorization(client, authorizationHeader);

            string jsonContent = JsonConvert.SerializeObject(objectToSend);
            StringContent httpContent = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            HttpResponseMessage response = await client.PostAsync(
                _servicesUrl.GetValueOrDefault(service),
                httpContent,
                cancellationToken)
                .ConfigureAwait(true);

            return await response.Content.ReadAsStringAsync().ConfigureAwait(true);
        }

        public async Task<string> PostFileAsync(
            Services service,
            Stream fileStream,
            string fileName,
            string versionGuid,
            CancellationToken cancellationToken = default,
            string? authorizationHeader = null)
        {
            HttpClientHandler handler = new HttpClientHandler();
#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (httpRequestMessage, cert, cetChain, policyErrors) => true;
#endif
            using HttpClient client = new HttpClient(handler);
            if (service == Services.UploadBuildZip)
                client.Timeout = BuildTransfer.Timeout;
            AddAuthorization(client, authorizationHeader);

            using MultipartFormDataContent content = new MultipartFormDataContent();
            content.Add(new StreamContent(fileStream), "file", fileName);
            content.Add(new StringContent(versionGuid), "versionGuid");

            HttpResponseMessage response = await client.PostAsync(
                _servicesUrl.GetValueOrDefault(service),
                content,
                cancellationToken)
                .ConfigureAwait(true);

            return await response.Content.ReadAsStringAsync().ConfigureAwait(true);
        }

        public async Task<HttpResponseMessage> GetResponseAsync(
            Services service,
            object parametersObject,
            string? rangeHeader,
            CancellationToken cancellationToken = default,
            string? authorizationHeader = null)
        {
            string query = GetParams(parametersObject);
            using HttpRequestMessage request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{_servicesUrl.GetValueOrDefault(service)}{query}");
            if (!string.IsNullOrWhiteSpace(authorizationHeader))
                request.Headers.TryAddWithoutValidation("Authorization", authorizationHeader);
            if (!string.IsNullOrWhiteSpace(rangeHeader))
                request.Headers.TryAddWithoutValidation("Range", rangeHeader);

            return await _streamingHttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
        }

        private static void AddAuthorization(HttpClient client, string? authorizationHeader)
        {
            if (!string.IsNullOrWhiteSpace(authorizationHeader))
                client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorizationHeader);
        }

        public async Task<string> UpdateAsync(
            Services service,
            object objectToSend,
            CancellationToken cancellationToken = default)
        {
            HttpClientHandler handler = new HttpClientHandler();
#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (httpRequestMessage, cert, cetChain, policyErrors) => true;
#endif
            using HttpClient client = new HttpClient(handler);

            string jsonContent = JsonConvert.SerializeObject(objectToSend);

            StringContent httpContent = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            HttpResponseMessage response = await client.PutAsync(
                _servicesUrl.GetValueOrDefault(service),
                httpContent,
                cancellationToken)
                .ConfigureAwait(true);

            return await response.Content.ReadAsStringAsync().ConfigureAwait(true);
        }

        public enum Services
        {
            GetCurrentVersion,
            CreateNewVersion,
            GetAllVersionsPaginated,
            GetAllReleasedVersionsPaginated,
            GetVersionDetails,
            ReleaseVersion,

            UploadVersionFile,
            GetAllVersionFiles,
            DownloadFile,
            DownloadFileRaw,
            UploadBuildZip,
            ConfirmBuildUpload,

            CreateNewUser,
            FindUserByEmail,
            FindUserByUserName,
            GetUserByGuid,
            GetAccountByUserGuid,
            UpdateAccount,

            Login,

            Log,

            CreateCharacter,
            GetAccountCaracters,
            GetCharacter,
        }
    }
}
