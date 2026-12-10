using JmcModLib.Utils;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;

namespace QuickSL.Core;

internal sealed class QuickSlNetworkMessageRouter(QuickSlMultiplayerController controller)
{
    private QuickSlMultiplayerState State => controller.State;

    public void RegisterHandlers(INetGameService netService)
    {
        if (!QuickSlMultiplayerFeature.IsEnabled)
        {
            return;
        }

        if (ReferenceEquals(State.RegisteredNetService, netService))
        {
            return;
        }

        UnregisterHandlers();
        State.RegisteredNetService = netService;
        if (netService.Type == NetGameType.Client)
        {
            netService.RegisterMessageHandler<ClientLoadJoinResponseMessage>(controller.Client.HandleNativeRunSave);
        }
        netService.RegisterMessageHandler<QuickSlSaveReceivedMessage>(controller.Host.HandleSaveReceived);
        netService.RegisterMessageHandler<QuickSlInitiateMessage>(controller.Host.HandleQuickSlInitiate);
        netService.RegisterMessageHandler<QuickSlInitiatePendingMessage>(controller.Client.HandleQuickSlInitiatePending);
        netService.RegisterMessageHandler<QuickSlInitiateResponseMessage>(controller.Client.HandleQuickSlInitiateResponse);
        netService.RegisterMessageHandler<QuickSlRequestMessage>(controller.Client.HandleQuickSlRequest);
        netService.RegisterMessageHandler<QuickSlVoteMessage>(controller.Host.HandleQuickSlVote);
        netService.RegisterMessageHandler<QuickSlExecuteMessage>(controller.Client.HandleQuickSlExecute);
        netService.RegisterMessageHandler<QuickSlLoadReadyMessage>(controller.Barrier.HandleQuickSlLoadReady);
        netService.RegisterMessageHandler<QuickSlLoadBeginMessage>(controller.Barrier.HandleQuickSlLoadBegin);
        netService.RegisterMessageHandler<QuickSlSetupReadyMessage>(controller.Barrier.HandleQuickSlSetupReady);
        netService.RegisterMessageHandler<QuickSlRunBeginMessage>(controller.Barrier.HandleQuickSlRunBegin);
        netService.RegisterMessageHandler<QuickSlCancelMessage>(controller.Client.HandleQuickSlCancel);
        netService.Disconnected += HandleRegisteredNetServiceDisconnected;
        ModLogger.Debug($"多人快速 SL：已注册网络消息处理器，模式={netService.Type}。");
    }

    internal void UnregisterHandlers()
    {
        if (State.RegisteredNetService == null)
        {
            return;
        }

        if (State.RegisteredNetService.Type == NetGameType.Client)
        {
            State.RegisteredNetService.UnregisterMessageHandler<ClientLoadJoinResponseMessage>(controller.Client.HandleNativeRunSave);
        }
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlSaveReceivedMessage>(controller.Host.HandleSaveReceived);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlInitiateMessage>(controller.Host.HandleQuickSlInitiate);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlInitiatePendingMessage>(controller.Client.HandleQuickSlInitiatePending);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlInitiateResponseMessage>(controller.Client.HandleQuickSlInitiateResponse);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlRequestMessage>(controller.Client.HandleQuickSlRequest);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlVoteMessage>(controller.Host.HandleQuickSlVote);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlExecuteMessage>(controller.Client.HandleQuickSlExecute);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlLoadReadyMessage>(controller.Barrier.HandleQuickSlLoadReady);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlLoadBeginMessage>(controller.Barrier.HandleQuickSlLoadBegin);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlSetupReadyMessage>(controller.Barrier.HandleQuickSlSetupReady);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlRunBeginMessage>(controller.Barrier.HandleQuickSlRunBegin);
        State.RegisteredNetService.UnregisterMessageHandler<QuickSlCancelMessage>(controller.Client.HandleQuickSlCancel);
        State.RegisteredNetService.Disconnected -= HandleRegisteredNetServiceDisconnected;
        State.RegisteredNetService = null;
        State.ResetForDisconnected();
    }

    private void HandleRegisteredNetServiceDisconnected(NetErrorInfo info)
    {
        controller.HandleRegisteredNetServiceDisconnected(info);
    }
}
