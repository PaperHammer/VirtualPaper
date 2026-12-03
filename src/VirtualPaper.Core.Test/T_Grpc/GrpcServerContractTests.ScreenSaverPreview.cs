using Google.Protobuf.WellKnownTypes;
using GrpcDotNetNamedPipes;
using Moq;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Grpc.Client;
using VirtualPaper.Grpc.Service.ScrCommands;
using VirtualPaper.GrpcServers;

namespace VirtualPaper.Core.Test.T_Grpc;

public partial class GrpcServerContractTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScreenSaverPreview_ForwardsCancellationAndReturnsActualResult(bool ready) {
        using var lifetime = new CancellationTokenSource();
        var control = new Mock<IScrControl>(MockBehavior.Strict);
        control.Setup(item => item.PreviewAsync(lifetime.Token)).ReturnsAsync(ready);
        var response = await new ScrCommandsServer(control.Object).Preview(new Empty(), new TestServerCallContext(lifetime.Token));
        Assert.AreEqual(ready, response.Value);
        control.Verify(item => item.PreviewAsync(lifetime.Token), Times.Once);
        control.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScreenSaverPreview_NamedPipeRoundTripUsesProductionClient(bool ready) {
        var control = new Mock<IScrControl>(MockBehavior.Strict);
        control.Setup(item => item.PreviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ready);
        string pipeName = $"VirtualPaper.Preview.Test.{Guid.NewGuid():N}";
        using var server = new NamedPipeServer(pipeName);
        Grpc_ScrCommandsService.BindService(server.ServiceBinder, new ScrCommandsServer(control.Object));
        server.Start();
        using var client = new ScrCommandsClient(new NamedPipeChannel(".", pipeName));
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.AreEqual(ready, await client.PreviewAsync(lifetime.Token));
        control.Verify(item => item.PreviewAsync(It.IsAny<CancellationToken>()), Times.Once);
        control.VerifyNoOtherCalls();
    }
}
