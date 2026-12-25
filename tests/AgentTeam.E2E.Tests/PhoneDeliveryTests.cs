using AgentTeam.Cli;
using System.Net;
using System.Net.Sockets;
namespace AgentTeam.E2E.Tests;
public class PhoneDeliveryTests
{
    [Fact]
    public async Task Compose_import_requires_explicit_server_before_Docker_access()
    {
        var root = Directory.CreateTempSubdirectory("compose-import-").FullName;
        var errors = new StringWriter();
        var env = new CliEnvironment { CurrentDirectory = root, UserHome = root, Error = errors, Out = new StringWriter(),
            Variables = new Dictionary<string,string?> { [CliEnvironment.ServerVariable] = "https://127.0.0.1:5199" } };
        Assert.Equal(2, await CliApp.RunAsync(["admin", "import-compose"], env));
        Assert.Contains("Specify --server", errors.ToString());
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Private_board_delivery(bool pinCase)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var root = Directory.CreateTempSubdirectory("review-phone-").FullName;
        var origin = $"https://127.0.0.1:{port}";
        CliEnvironment Env(string folder) => new CliEnvironment
        {
            CurrentDirectory = root, UserHome = root, Variables = new Dictionary<string,string?>
            {
                [CliEnvironment.HomeVariable] = Path.Combine(root,folder),
                [CliEnvironment.ServerVariable] = origin,
            },
            Out = new StringWriter(), Error = new StringWriter()
        };
        var env=Env("private");
        using var stop = new CancellationTokenSource();
        var serving=CliApp.RunAsync(["serve","--port",port.ToString(),"--network","--local-compose","--origin",origin],env,stop.Token);
        try
        {
            for (var i=0; i<100 && !serving.IsCompleted; i++)
            {
                if(File.Exists(Path.Combine(env.DataDirectory,"admin.token")) && await CliApp.RunAsync(["health"],env)==0) break;
                await Task.Delay(50);
            }
            Assert.False(serving.IsCompleted);
            Assert.Equal(0,await CliApp.RunAsync(["health"],env));
            if(pinCase)
            {
                var client=Env("client");
                Directory.CreateDirectory(client.DataDirectory);
                File.Copy(Path.Combine(env.DataDirectory,"server.crt"),Path.Combine(client.DataDirectory,"server.crt"));
                File.WriteAllText(Path.Combine(client.DataDirectory,"admin.origin"),"https://127.0.0.1:12345");
                Assert.NotEqual(0,await CliApp.RunAsync(["health"],client));
                return;
            }
            Assert.Equal(0,await CliApp.RunAsync(["init","--name","phone"],env));
            var output=new StringWriter();
            Assert.Equal(0,await CliApp.RunAsync(["board","--web","--no-open","--qr","--answer"],env with {Out=output}));
            var text=output.ToString();
            var width=text.Split('\n').Where(s=>s.Contains('█')).Max(s=>s.Length);
            Assert.Contains("columns", text);
            var rows = text.Split('\n').Where(s => s.Contains('█')).ToArray();
            var pixels = rows.SelectMany(row => row.Chunk(2).Select(c => c[0] == '█' ? (byte)0 : (byte)255)).ToArray();
            var source = new ZXing.RGBLuminanceSource(pixels, width / 2, rows.Length, ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
            var decoded = new ZXing.BarcodeReaderGeneric().Decode(source);
            Assert.NotNull(decoded);
            Assert.True(text.Contains(decoded.Text, StringComparison.Ordinal));
            var position=text.IndexOf("https://",StringComparison.Ordinal);
            var expires=text.IndexOf("Answer link valid",StringComparison.Ordinal);
            Assert.True(position>=0 && expires>=0 && expires<position,$"QR columns {width}, URL offset {position}, answer expiration offset {expires}");
        }
        finally
        {
            stop.Cancel();
            await serving;
            Directory.Delete(root,true);
        }
    }
}
