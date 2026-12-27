using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using BUGrockLauncher.Helpers;

namespace BUGrockLauncher.Services
{
    public sealed record StorePackageLocation(string Url, string? FileDigest);

    public sealed class MicrosoftStoreClient
    {
        private static readonly XNamespace SoapEnvelopeNs = "http://www.w3.org/2003/05/soap-envelope";
        private static readonly XNamespace WsAddressingNs = "http://www.w3.org/2005/08/addressing";
        private static readonly XNamespace WsSecurityNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
        private static readonly XNamespace WsUtilityNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
        private static readonly XNamespace WuAuthNs = "http://schemas.microsoft.com/msus/2014/10/WindowsUpdateAuthorization";
        private static readonly XNamespace WuClientNs = "http://www.microsoft.com/SoftwareDistribution/Server/ClientWebService";

        private const string ExtendedUpdateAction = "http://www.microsoft.com/SoftwareDistribution/Server/ClientWebService/GetExtendedUpdateInfo2";

        private const string DesktopDeviceAttributes =
            "E:BranchReadinessLevel=CBB&CurrentBranch=vb_release&FlightRing=Retail&InstallLanguage=en-US" +
            "&OSUILocale=en-US&InstallationType=Client&OSSkuId=48&App=WU&AppVer=10.0.19045.3803" +
            "&OSArchitecture=AMD64&IsDeviceRetailDemo=0&IsFlightingEnabled=0&TelemetryLevel=1" +
            "&DefaultUserRegion=244&WuClientVer=10.0.19045.3803&OSVersion=10.0.19045.3803&DeviceFamily=Windows.Desktop";

        private string? _userAuthTicket;

        public string EndpointUrl => AppConfig.WuSecuredUrl;

        public void SetUserAuthTicket(string? ticket)
        {
            _userAuthTicket = string.IsNullOrWhiteSpace(ticket) ? null : ticket;
        }

        public XDocument CreateExtendedInfoEnvelope(string updateId, string revisionNumber)
        {
            DateTime utcNow = DateTime.UtcNow;
            string endpoint = EndpointUrl;

            var ticketNodes = new List<XElement>();
            if (!string.IsNullOrEmpty(_userAuthTicket))
            {
                ticketNodes.Add(new XElement("TicketType",
                    new XAttribute("Name", "MSA"),
                    new XAttribute("Version", "1.0"),
                    new XAttribute("Policy", "MBI_SSL"),
                    new XElement("User", _userAuthTicket)));
            }

            ticketNodes.Add(new XElement("TicketType",
                new XAttribute("Name", "AAD"),
                new XAttribute("Version", "1.0"),
                new XAttribute("Policy", "MBI_SSL"),
                string.Empty));

            var ticketsElement = new XElement(WuAuthNs + "WindowsUpdateTicketsToken",
                new XAttribute(WsUtilityNs + "id", "ClientMSA"),
                new XAttribute(XNamespace.Xmlns + "wsu", WsUtilityNs),
                new XAttribute(XNamespace.Xmlns + "wuws", WuAuthNs),
                ticketNodes);

            var securityElement = new XElement(WsSecurityNs + "Security",
                new XAttribute(SoapEnvelopeNs + "mustUnderstand", "1"),
                new XAttribute(XNamespace.Xmlns + "o", WsSecurityNs),
                new XElement(WsUtilityNs + "Timestamp",
                    new XElement(WsUtilityNs + "Created", utcNow.ToString("O")),
                    new XElement(WsUtilityNs + "Expires", utcNow.AddMinutes(5).ToString("O"))),
                ticketsElement);

            var header = new XElement(SoapEnvelopeNs + "Header",
                new XElement(WsAddressingNs + "Action",
                    new XAttribute(SoapEnvelopeNs + "mustUnderstand", "1"),
                    ExtendedUpdateAction),
                new XElement(WsAddressingNs + "MessageID", $"urn:uuid:{Guid.NewGuid()}"),
                new XElement(WsAddressingNs + "To",
                    new XAttribute(SoapEnvelopeNs + "mustUnderstand", "1"),
                    endpoint),
                securityElement);

            var body = new XElement(SoapEnvelopeNs + "Body",
                new XElement(WuClientNs + "GetExtendedUpdateInfo2",
                    new XElement(WuClientNs + "updateIDs",
                        new XElement(WuClientNs + "UpdateIdentity",
                            new XElement(WuClientNs + "UpdateID", updateId),
                            new XElement(WuClientNs + "RevisionNumber", revisionNumber))),
                    new XElement(WuClientNs + "infoTypes",
                        new XElement(WuClientNs + "XmlUpdateFragmentType", "FileUrl")),
                    new XElement(WuClientNs + "deviceAttributes", DesktopDeviceAttributes)));

            var envelope = new XElement(SoapEnvelopeNs + "Envelope",
                new XAttribute(XNamespace.Xmlns + "a", WsAddressingNs),
                new XAttribute(XNamespace.Xmlns + "s", SoapEnvelopeNs),
                header,
                body);

            return new XDocument(envelope);
        }

        public async Task<IReadOnlyList<StorePackageLocation>> QueryFileLocationsAsync(
            HttpClient httpClient,
            string updateId,
            string revisionNumber,
            CancellationToken cancellationToken)
        {
            XDocument envelope = CreateExtendedInfoEnvelope(updateId, revisionNumber);
            string serializedXml = SerializeWithoutDeclaration(envelope);

            using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUrl)
            {
                Content = new StringContent(serializedXml, Encoding.UTF8, "application/soap+xml")
            };

            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            string responseText = await response.Content.ReadAsStringAsync(cancellationToken);
            XDocument responseDoc = XDocument.Parse(responseText);

            return ParseFileLocations(responseDoc);
        }

        public static IReadOnlyList<StorePackageLocation> ParseFileLocations(XDocument responseDoc)
        {
            return responseDoc
                .Descendants(WuClientNs + "FileLocation")
                .Select(node => new StorePackageLocation(
                    Url: node.Element(WuClientNs + "Url")?.Value?.Trim() ?? string.Empty,
                    FileDigest: node.Element(WuClientNs + "FileDigest")?.Value?.Trim()))
                .Where(loc => !string.IsNullOrEmpty(loc.Url))
                .ToList();
        }

        private static string SerializeWithoutDeclaration(XDocument document)
        {
            var sb = new StringBuilder();
            using (XmlWriter writer = XmlWriter.Create(sb, new XmlWriterSettings
            {
                Indent = false,
                OmitXmlDeclaration = true
            }))
            {
                document.Save(writer);
            }
            return sb.ToString();
        }
    }
}
