using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace PocketNotes
{
    public sealed class IntegrationSettings
    {
        public string VisionProvider = "";
        public string OpenAiModel = "gpt-4.1-mini";
        public string ProtectedOpenAiKey = "";
        public string ProtectedDeepSeekKey = "";
        public string OllamaUrl = "http://127.0.0.1:11434";
        public string OllamaModel = "";
        public string WebDavUrl = "";
        public string WebDavUser = "";
        public string ProtectedWebDavPassword = "";
        public bool AutoSync;

        internal IntegrationSettings Copy() { return (IntegrationSettings)MemberwiseClone(); }
    }

    internal static class IntegrationSecret
    {
        internal static string Protect(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
        }

        internal static string Reveal(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
        }

        internal static Uri ServiceUrl(string text, bool allowLocalHttp)
        {
            Uri address;
            if (!Uri.TryCreate(text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out address)
                || (address.Scheme != Uri.UriSchemeHttps && !(allowLocalHttp && address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
                || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
                throw new ArgumentException(Ui.Format("请输入 HTTPS 服务地址。本机服务可用 HTTP。", "Enter an HTTPS service URL. Localhost may use HTTP."));
            return address;
        }
    }

    internal sealed partial class Storage
    {
        internal string IntegrationPath(string name) { return Path.Combine(folder, name); }
        internal IntegrationSettings ReadIntegrations()
        {
            string path = IntegrationPath("integrations.xml");
            if (!File.Exists(path)) return new IntegrationSettings();
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 65536 }))
                return (IntegrationSettings)new XmlSerializer(typeof(IntegrationSettings)).Deserialize(reader);
        }

        internal void WriteIntegrations(IntegrationSettings value)
        {
            AtomicFile.Write(IntegrationPath("integrations.xml"), file => {
                using (var stream = File.Create(file)) new XmlSerializer(typeof(IntegrationSettings)).Serialize(stream, value);
            });
        }
    }

    internal sealed partial class MainWindow
    {
        private IntegrationSettings integrations;

        private IntegrationSettings Integrations
        {
            get
            {
                if (integrations != null) return integrations;
                try { integrations = storage.ReadIntegrations(); }
                catch (Exception error) { FeatureLog.Write("integrations", error.GetType().Name); integrations = new IntegrationSettings(); }
                return integrations;
            }
        }

        private void SaveIntegrations(IntegrationSettings settings)
        {
            storage.WriteIntegrations(settings);
            integrations = settings;
        }
    }
}
