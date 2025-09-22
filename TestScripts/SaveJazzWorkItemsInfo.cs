using System.Text.RegularExpressions;
using CsvHelper.Configuration;
using System.Globalization;
using NUnit.Framework;
using System.Net;
using RestSharp;
using CsvHelper;
using System.Threading;

namespace SaveJazzWorkItemsInfo.TestScripts
{
    public class SaveJazzWorkItemsInfo
    {
        private static string? currentCookie = null;

        private static string? Cookie()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;

            var client = new RestClient("https://clm.caixaseguros.intranet/ccm");
            var request = new RestRequest("auth/j_security_check", Method.POST);
            request.AddParameter("j_username", "CXT74997");
            request.AddParameter("j_password", "_%q8jwB=FF/.9-u"); // Troque pela senha real

            var response = client.Execute(request);
            var cookie = response.Cookies.FirstOrDefault(c => c.Name == "LtpaToken2")?.Value;

            if (cookie == null)
            {
                Console.WriteLine("[ERRO] Cookie LtpaToken2 não retornado.");
                File.AppendAllText("log.txt", $"[LOGIN ERROR] Status: {response.StatusCode}, Content: {response.Content}\n");
            }

            return cookie;
        }

        private static string GetValidCookie()
        {
            if (string.IsNullOrEmpty(currentCookie))
            {
                currentCookie = Cookie();
            }

            return currentCookie!;
        }

        private static string? ReturnXMLContentById(string id)
        {
            var cookie = GetValidCookie();

            if (string.IsNullOrEmpty(cookie))
            {
                Console.WriteLine($"[ERRO] Cookie inválido ao tentar acessar ID {id}");
                return null;
            }

            var client = new RestClient($"https://clm.caixaseguros.intranet/ccm/resource/itemName/com.ibm.team.workitem.WorkItem/{id}");
            var request = new RestRequest(Method.GET);
            request.AddHeader("Accept", "application/rdf+xml");
            request.AddHeader("Cookie", $"LtpaToken2={cookie}");
            var response = client.Execute(request);
            

            if (response.Content?.TrimStart().StartsWith("<!DOCTYPE html") == true)
            {
                Console.WriteLine($"[AVISO] Sessão expirada. Renovando cookie para ID {id}...");
                currentCookie = Cookie();
                if (string.IsNullOrEmpty(currentCookie))
                    return null;

                // Reexecuta a requisição com novo cookie
                request = new RestRequest(Method.GET);
                request.AddHeader("Accept", "application/rdf+xml");
                request.AddHeader("Cookie", $"LtpaToken2={currentCookie}");
                response = client.Execute(request);
            }

            return response.Content;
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


        [Test]
        public void ReadAndSaveJazzWorkItemsInfo()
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
                TrimOptions = TrimOptions.Trim,
            };

            List<dynamic> workItems;
            using (var reader = new StreamReader(csvFilePath))
            using (var csv = new CsvReader(reader, config))
            {
                workItems = csv.GetRecords<dynamic>().ToList();
            }

            foreach (var record in workItems)
            {
                var tipo = record.Tipo;
                var id = record.ID;

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(tipo))
                {
                    Console.WriteLine("[AVISO] ID ou Tipo vazio. Pulando...");
                    continue;
                }

                string folderPath = Path.Combine(outputFolder, id);
                Directory.CreateDirectory(folderPath);

                string txtFilePath = Path.Combine(folderPath, $"{tipo}-{id}.txt");

                var xml = ReturnXMLContentById(id);
                if (string.IsNullOrEmpty(xml))
                {
                    Console.WriteLine($"[ERRO] XML vazio ou inválido para ID {id}");
                    File.AppendAllText("log.txt", $"[XML VAZIO] ID: {id}\n");
                    continue;
                }

                var anexos = GetAllAttachments(xml);
                Console.WriteLine($"[INFO] ID {id} possui {anexos.Count} anexo(s).");

                if (anexos.Count == 0)
                {
                    Console.WriteLine($"[INFO] Nenhum anexo encontrado para ID {id}");
                }

                foreach (var anexo in anexos)
                {
                    var rawFileName = anexo.Nome;
                    var url = anexo.Url;

                    try
                    {
                        string safeFileName = string.Join("_", rawFileName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();

                        if (string.IsNullOrWhiteSpace(safeFileName))
                        {
                            safeFileName = "anexo_sem_nome_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        }

                        string fullPath = Path.Combine(folderPath, safeFileName);

                        if (!File.Exists(fullPath))
                        {
                            Console.WriteLine($"[DOWNLOAD] Baixando: {safeFileName} ({url})");

                            using (var wc = new WebClient())
                            {
                                wc.Headers.Add(HttpRequestHeader.Cookie, $"LtpaToken2={GetValidCookie()}");
                                var data = wc.DownloadData(url);
                                File.WriteAllBytes(fullPath, data);
                                Thread.Sleep(300);
                            }
                        }
                        else
                        {
                            Console.WriteLine($"[ANEXO] Já existe: {safeFileName}");
                        }
                    }
                    catch (WebException webEx)
                    {
                        using var reader = new StreamReader(webEx.Response?.GetResponseStream() ?? Stream.Null);
                        var responseText = reader.ReadToEnd();
                        File.AppendAllText("log.txt", $"Erro ao baixar anexo '{rawFileName}' de ID {id}: {webEx.Message}\n{responseText}\nURL: {url}\n");
                        Console.WriteLine($"[ERRO HTTP] {rawFileName}: {webEx.Message}");
                    }
                    catch (Exception ex)
                    {
                        File.AppendAllText("log.txt", $"Erro inesperado ao processar anexo '{rawFileName}' de ID {id}: {ex.Message}\nURL: {url}\n");
                        Console.WriteLine($"[ERRO GERAL] {rawFileName}: {ex.Message}");
                    }
                }

                try
                {
                    using var writer = new StreamWriter(txtFilePath);
                    foreach (var kv in record)
                    {
                        writer.WriteLine($"{kv.Key}: {kv.Value}");
                    }

                    Console.WriteLine($"[OK] Dados salvos para ID {id}.");                    
                }
                catch (Exception ex)
                {
                    File.AppendAllText("log.txt", $"[ERRO WRITE TXT] ID {id}: {ex.Message}\n");
                    Console.WriteLine($"[ERRO] Ao gravar TXT de ID {id}: {ex.Message}");
                }
            }

            Console.WriteLine("Processo concluído.");
        }
    }
}

public class Anexo
{
    public string Nome { get; set; }
    public string Url { get; set; }
}
