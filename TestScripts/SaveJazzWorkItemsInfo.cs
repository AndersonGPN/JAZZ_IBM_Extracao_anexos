using System.Text.RegularExpressions;
using CsvHelper.Configuration;
using System.Globalization;
using NUnit.Framework;
using System.Net;
using CsvHelper;
using System.Collections.Concurrent;
using System.Net.Http;
using RestSharp;

namespace SaveJazzWorkItemsInfo.TestScripts
{
    public class SaveJazzWorkItemsInfo
    {
        private static readonly HttpClient httpClient = new HttpClient(new HttpClientHandler
        {
            UseCookies = false
        });

        [OneTimeTearDown]
        public static void Cleanup()
        {
            httpClient.Dispose();
        }

        private static string? currentCookie = null;
        private static readonly object cookieLock = new();
        private static readonly object logLock = new();

        private const int MaxDegreeOfParallelism_WorkItems = 4;
        private const int MaxDegreeOfParallelism_Anexos = 5;

        private static string? Cookie()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;

            var client = new RestClient("https://clm.caixaseguros.intranet/ccm");
            var request = new RestRequest("auth/j_security_check", Method.POST);
            request.AddParameter("j_username", "USER");
            request.AddParameter("j_password", "PASSWORD"); // Troque pela senha real

            var response = client.Execute(request);
            var cookie = response.Cookies.FirstOrDefault(c => c.Name == "LtpaToken2")?.Value;

            if (cookie == null)
            {
                Log($"[LOGIN ERROR] Status: {response.StatusCode}, Content: {response.Content}");
            }

            return cookie;
        }

        private static string GetValidCookie()
        {
            lock (cookieLock)
            {
                if (string.IsNullOrEmpty(currentCookie))
                {
                    currentCookie = Cookie();
                }
                return currentCookie!;
            }
        }

        private static async Task<string?> GetWorkItemXmlAsync(string id)
        {
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"https://clm.caixaseguros.intranet/ccm/resource/itemName/com.ibm.team.workitem.WorkItem/{id}");
                request.Headers.Add("Accept", "application/rdf+xml");
                request.Headers.Add("Cookie", $"LtpaToken2={GetValidCookie()}");

                var response = await httpClient.SendAsync(request);
                var content = await response.Content.ReadAsStringAsync();

                if (content.TrimStart().StartsWith("<!DOCTYPE html"))
                {
                    Console.WriteLine($"[INFO] Cookie expirado para ID {id}, renovando...");
                    lock (cookieLock)
                    {
                        currentCookie = Cookie();
                    }

                    request = new HttpRequestMessage(HttpMethod.Get, $"https://clm.caixaseguros.intranet/ccm/resource/itemName/com.ibm.team.workitem.WorkItem/{id}");
                    request.Headers.Add("Accept", "application/rdf+xml");
                    request.Headers.Add("Cookie", $"LtpaToken2={GetValidCookie()}");

                    response = await httpClient.SendAsync(request);
                    content = await response.Content.ReadAsStringAsync();
                }

                return content;
            }
            catch (HttpRequestException ex)
            {
                Log($"[NETWORK ERROR] ID {id}: {ex.Message}");
                return null;
            }
            catch (Exception ex)
            {
                Log($"[UNEXPECTED ERROR] ID {id}: {ex.Message}");
                return null;
            }
        }

        private static List<Anexo> GetAllAttachments(string xml)
        {
            var regex = new Regex(
                @"<rdf:Description[^>]*>.*?<rdf:object rdf:resource=""(?<url>https://clm\.caixaseguros\.intranet/ccm/resource/itemOid/com\.ibm\.team\.workitem\.Attachment/[^""]+)""[^>]*>.*?<dcterms:title>(?<title>[^<]+)</dcterms:title>.*?</rdf:Description>",
                RegexOptions.Singleline
            );

            var anexos = new List<Anexo>();
            foreach (Match match in regex.Matches(xml))
            {
                anexos.Add(new Anexo
                {
                    Nome = match.Groups["title"].Value,
                    Url = match.Groups["url"].Value
                });
            }

            return anexos;
        }

        private static void Log(string message)
        {
            lock (logLock)
            {
                File.AppendAllText("log.txt", message + Environment.NewLine);
            }
        }

        [Test]
        public async Task ReadAndSaveJazzWorkItemsInfo()
        {
            var basePath = Directory.GetParent(AppContext.BaseDirectory)?.Parent?.Parent?.Parent?.FullName;
            var csvFilePath = Path.Combine(basePath!, "workitens.csv");
            var outputFolder = Path.Combine(basePath!, "SavedJazzWorkItemsInfo");

            Directory.CreateDirectory(outputFolder);

            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                Delimiter = "\t",
                HasHeaderRecord = true,
                IgnoreBlankLines = true,
                BadDataFound = null,
                TrimOptions = TrimOptions.Trim
            };

            List<dynamic> workItems;
            using (var reader = new StreamReader(csvFilePath))
            using (var csv = new CsvReader(reader, config))
            {
                workItems = csv.GetRecords<dynamic>().ToList();
            }

            await Parallel.ForEachAsync(workItems, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism_WorkItems }, async (record, ct) =>
            {
                var dict = (IDictionary<string, object>)record;

                var tipo = dict["Tipo"]?.ToString();
                var id = dict["ID"]?.ToString();

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(tipo))
                {
                    Console.WriteLine("[AVISO] ID ou Tipo vazio. Pulando...");
                    return;
                }

                string folderPath = Path.Combine(outputFolder, id);
                Directory.CreateDirectory(folderPath);
                string txtFilePath = Path.Combine(folderPath, $"{tipo}-{id}.txt");

                var xml = await GetWorkItemXmlAsync(id);
                if (string.IsNullOrEmpty(xml))
                {
                    Log($"[XML VAZIO] ID: {id}");
                    return;
                }

                var anexos = GetAllAttachments(xml);
                Console.WriteLine($"[INFO] ID {id} possui {anexos.Count} anexo(s).");

                await Parallel.ForEachAsync(anexos, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism_Anexos }, async (anexo, ct2) =>
                {
                    try
                    {
                        string safeFileName = string.Join("_", anexo.Nome.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();

                        if (string.IsNullOrWhiteSpace(safeFileName))
                        {
                            safeFileName = "anexo_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        }

                        string fullPath = Path.Combine(folderPath, safeFileName);

                        if (!File.Exists(fullPath))
                        {
                            var request = new HttpRequestMessage(HttpMethod.Get, anexo.Url);
                            request.Headers.Add("Cookie", $"LtpaToken2={GetValidCookie()}");

                            var response = await httpClient.SendAsync(request);
                            response.EnsureSuccessStatusCode();

                            var data = await response.Content.ReadAsByteArrayAsync();
                            await File.WriteAllBytesAsync(fullPath, data);
                        }
                        else
                        {
                            Console.WriteLine($"[INFO] Anexo já existe: {safeFileName}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"Erro ao baixar anexo '{anexo.Nome}' de ID {id}: {ex.Message}");
                    }
                });

                try
                {
                    using var writer = new StreamWriter(txtFilePath);
                    foreach (var kv in dict)
                    {
                        writer.WriteLine($"{kv.Key}: {kv.Value}");
                    }

                    Console.WriteLine($"[OK] Dados salvos para ID {id}");
                }
                catch (Exception ex)
                {
                    Log($"Erro ao gravar TXT do ID {id}: {ex.Message}");
                }
            });

            Console.WriteLine("✅ Processo concluído.");
        }
    }

    public class Anexo
    {
        public string Nome { get; set; }
        public string Url { get; set; }
    }
}
