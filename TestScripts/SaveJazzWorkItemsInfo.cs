using System.Text.RegularExpressions;
using CsvHelper.Configuration;
using System.Globalization;
using NUnit.Framework;
using System.Net;
using RestSharp;
using CsvHelper;

namespace SaveJazzWorkItemsInfo.TestScripts
{
    public class SaveJazzWorkItemsInfo
    {
        private static string? Cookie()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
            var client = new RestClient("https://clm.caixaseguros.intranet/ccm");
            var request = new RestRequest("auth/j_security_check", Method.POST);
            request.AddParameter("j_username", "CXT74997");
            request.AddParameter("j_password", "");
            var response = client.Execute(request);
            return response.Cookies.FirstOrDefault(c => c.Name == "LtpaToken2")?.Value;
        }

        private static string? ReturnXMLContentById(string id, string cookie)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
            var client = new RestClient($"https://clm.caixaseguros.intranet/ccm/resource/itemName/com.ibm.team.workitem.WorkItem/{id}");
            var request = new RestRequest(Method.GET);
            request.AddHeader("Accept", "application/rdf+xml");
            request.AddHeader("Cookie", $"LtpaToken2={cookie}");
            return @client.Execute(request).Content;
        }

        private static List<(string Nome, string Url)> GetAllAttachments(string xml)
        {
            var regex = new Regex(
               @"<rdf:Description[^>]*>.*?<rdf:object rdf:resource=""(?<url>https://clm\.caixaseguros\.intranet/ccm/resource/itemOid/com\.ibm\.team\.workitem\.Attachment/[^""]+)""[^>]*>.*?<dcterms:title>(?<title>[^<]+)</dcterms:title>.*?</rdf:Description>",
               RegexOptions.Singleline
           );
            var anexos = new List<(string Nome, string Url)>();
            regex.Matches(xml).ToList().ForEach(m => anexos.Add((m.Groups["title"].Value, m.Groups["url"].Value)));            
            return anexos;
        }

        [Test]
        public void ReadAndSaveJazzWorkItemsInfoAsync()
        {
            var basePath = Directory.GetParent(AppContext.BaseDirectory)?.Parent?.Parent?.Parent?.FullName;
            var csvFilePath = $@"{basePath}\workitens.csv";
            var outputFolder = $@"{basePath}\SavedJazzWorkItemsInfo";
            var cookie = Cookie();
            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                Delimiter = "\t",
                HasHeaderRecord = true,
                IgnoreBlankLines = true,
                BadDataFound = null,
                TrimOptions = TrimOptions.Trim,
            };
            foreach (var record in new CsvReader(new StreamReader(csvFilePath), config).GetRecords<dynamic>())
            {
                var tipo = record.Tipo;
                if ((tipo == "Demanda" || tipo == "Tarefa"))
                {
                    var id = record.ID;
                    string folderPath = Path.Combine(outputFolder, id);
                    Directory.CreateDirectory(folderPath);
                    foreach (var anexo in GetAllAttachments(ReturnXMLContentById(id, cookie)))
                    {
                        using (var wc = new WebClient())
                        {
                            try
                            {
                                wc.Headers.Add(HttpRequestHeader.Cookie, $"LtpaToken2={cookie}");
                                wc.DownloadFile(anexo.Item2, $"{folderPath}/{anexo.Item1.Replace(": ", "_")}");
                            }
                            catch (Exception e)
                            {
                                Console.WriteLine($"Erro ao baixar {anexo.Item2}: {e.InnerException}");
                            }
                        }
                    }
                    using var writer = new StreamWriter(Path.Combine(folderPath, $"{tipo}-{id}.txt"));
                    foreach (var kv in record)
                    {
                        writer.WriteLine($"{kv.Key}: {kv.Value}");
                    }
                }                         
            }
        }
    }
}
