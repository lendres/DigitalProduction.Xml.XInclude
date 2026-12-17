using DigitalProduction.Xml.XInclude;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DigitalProduction.UnitTests;

public class ResourceTests
{
	[Fact]
	public void LocalTextInclude()
	{
		string path = Path.GetTempFileName();
		try
		{
			const string text = "café & <text>";
			File.WriteAllText(path, text);
			string xml = $"""<root xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="{new Uri(path).AbsoluteUri}" parse="text"/></root>""";
			using XmlReader source = XmlReader.Create(new StringReader(xml), null, new Uri(path + ".xml").AbsoluteUri);
			using XIncludingReader reader = new(source);
			Assert.Equal(text, XDocument.Load(reader).Root?.Value);
		}
		finally
		{
			File.Delete(path);
		}
	}

	[Theory]
	[InlineData("200 OK", "<item>included</item>", "included")]
	[InlineData("404 Not Found", "", "fallback")]
	public async Task HttpInclude(string status, string content, string expected)
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();
		string xml = $"""
			<root xmlns:xi="http://www.w3.org/2001/XInclude">
				<xi:include href="http://{listener.LocalEndpoint}/item" accept="application/xml">
					<xi:fallback><item>fallback</item></xi:fallback>
				</xi:include>
			</root>
			""";

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(15));
		Task<XDocument> document = Task.Run(() =>
		{
			using XmlReader source = XmlReader.Create(new StringReader(xml), null, $"http://{listener.LocalEndpoint}/index.xml");
			using XIncludingReader reader = new(source);
			return XDocument.Load(reader);
		}, timeout.Token);

		using TcpClient client = await listener.AcceptTcpClientAsync(timeout.Token);
		using NetworkStream stream = client.GetStream();
		using StreamReader request = new(stream);
		List<string> headers = [];
		while (await request.ReadLineAsync(timeout.Token) is { Length: > 0 } line)
		{
			headers.Add(line);
		}

		byte[] response = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/xml\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n{content}");
		await stream.WriteAsync(response, timeout.Token);

		XDocument result = await document.WaitAsync(timeout.Token);
		Assert.Contains("Accept: application/xml", headers);
		Assert.Equal(expected, result.Root?.Element("item")?.Value);
	}
}
