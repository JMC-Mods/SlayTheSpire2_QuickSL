using JmcModLib.Utils;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using QuickSL.UI;

namespace QuickSL.Core;

internal sealed class QuickSlClientFlow(QuickSlMultiplayerController controller)
{
    private QuickSlMultiplayerState State => controller.State;

    private QuickSlMultiplayerContext Context => controller.Context;

    private QuickSlNetworkSender Sender => controller.Sender;

    private QuickSlMultiplayerReloader Reloader => controller.Reloader;

    public Task RunClientAsync()
    {
        if (!Context.TryGetValidatedMultiplayerContext(requireHost: false, out _, out RunManager? runManager, out INetGameService? netService))
        {
            return Task.CompletedTask;
        }

        if (Context.IsCombatStateSyncInProgress(runManager))
        {
            ModLogger.Warn("多人快速 SL 失败：当前多人状态同步尚未完成，请稍后再试。");
            return Task.CompletedTask;
        }

        if (netService.Type != NetGameType.Client || netService is not INetClientGameService clientService)
        {
            ModLogger.Warn($"多人快速 SL 失败：当前不是客机模式，NetService={netService.Type}。");
            return Task.CompletedTask;
        }

        if (State.ClientInitiateState != null)
        {
            ModLogger.Warn("多人快速 SL：已向主机发起请求，正在等待主机处理。");
            return Task.CompletedTask;
        }

        if (State.ActiveClientRequestId.HasValue || State.PendingClientSave != null)
        {
            ModLogger.Warn("多人快速 SL：已有主机请求正在处理，暂不重复发起。");
            return Task.CompletedTask;
        }

        uint clientRequestId = controller.CreateRequestId();
        var initiateState = new ClientInitiateState(clientRequestId);
        State.ClientInitiateState = initiateState;

        if (!Sender.TrySendClientMessage(
                clientService,
                new QuickSlInitiateMessage
                {
                    ClientRequestId = clientRequestId
                }))
        {
            if (ReferenceEquals(State.ClientInitiateState, initiateState))
            {
                State.ClientInitiateState = null;
            }

            return Task.CompletedTask;
        }

        ModLogger.Info($"多人快速 SL：已向主机发起 SL 请求，ClientRequestId={clientRequestId}。");
        return Task.CompletedTask;
    }

    public void HandleQuickSlInitiatePending(QuickSlInitiatePendingMessage message, ulong senderId)
    {
        if (!Sender.IsExecuteSenderValid(senderId))
        {
            ModLogger.Warn($"多人快速 SL：收到非法主机等待确认消息，Sender={senderId}，ClientRequestId={message.ClientRequestId}。");
            return;
        }

        ClientInitiateState? initiateState = State.ClientInitiateState;
        if (initiateState == null || initiateState.ClientRequestId != message.ClientRequestId)
        {
            ModLogger.Warn($"多人快速 SL：收到过期或未知的主机等待确认消息，ClientRequestId={message.ClientRequestId}。");
            return;
        }

        QuickSlPopupService.ShowWaitingForHost(message.ClientRequestId);
        ModLogger.Info($"多人快速 SL：主机正在确认客机发起请求，ClientRequestId={message.ClientRequestId}。");
    }

    public void HandleQuickSlInitiateResponse(QuickSlInitiateResponseMessage message, ulong senderId)
    {
        if (!Sender.IsExecuteSenderValid(senderId))
        {
            ModLogger.Warn($"多人快速 SL：收到非法主机确认回复，Sender={senderId}，ClientRequestId={message.ClientRequestId}。");
            return;
        }

        ClientInitiateState? initiateState = State.ClientInitiateState;
        if (initiateState == null || initiateState.ClientRequestId != message.ClientRequestId)
        {
            ModLogger.Warn($"多人快速 SL：收到过期或未知的主机确认回复，ClientRequestId={message.ClientRequestId}。");
            return;
        }

        if (initiateState.HostRequestId is uint previousId)
        {
            if (message.Approved || previousId != message.HostRequestId)
            {
                return;
            }

            ClearClientRequest(previousId);
        }

        QuickSlPopupService.CloseWaiting(message.ClientRequestId);

        if (!message.Approved)
        {
            State.ClientInitiateState = null;
            _ = TaskHelper.RunSafely(message.Reason switch
            {
                QuickSlCancelReason.Disabled =>
                    QuickSlPopupService.ShowClientInitiationDisabledAsync(message.ClientRequestId),
                QuickSlCancelReason.Rejected =>
                    QuickSlPopupService.ShowHostRejectedClientInitiationAsync(message.ClientRequestId),
                _ => QuickSlPopupService.ShowQuickSlCanceledAsync(message.ClientRequestId)
            });
            ModLogger.Warn($"多人快速 SL：主机拒绝了客机发起请求，原因={message.Reason}。");
            return;
        }

        if (State.PendingClientSave != null || State.ActiveClientRequestId.HasValue)
        {
            State.ClientInitiateState = null;
            ModLogger.Warn($"多人快速 SL：已有其他主机请求，忽略重叠的发起回复，RequestId={message.HostRequestId}。");
            return;
        }

        initiateState.HostRequestId = message.HostRequestId;
        State.PendingClientSave = new ClientSaveTransfer(message.HostRequestId);
        if (message.WaitingForOtherPlayers)
        {
            QuickSlPopupService.ShowWaitingForPlayers(message.HostRequestId);
        }

        ModLogger.Info($"多人快速 SL：主机已同意客机发起请求，等待同步执行，RequestId={message.HostRequestId}。");
    }

    public void HandleQuickSlRequest(QuickSlRequestMessage message, ulong senderId)
    {
        if (!Context.TryGetValidatedMultiplayerContext(requireHost: false, out _, out RunManager? runManager, out INetGameService? netService))
        {
            if (Context.TryGetCurrentClientServiceForHost(senderId, out _))
            {
                Sender.SendClientVote(message.RequestId, approved: false);
                ModLogger.Warn($"多人快速 SL：当前状态无法响应主机请求，已拒绝 RequestId={message.RequestId}。");
            }

            return;
        }

        if (netService.Type != NetGameType.Client || netService is not INetClientGameService clientService)
        {
            ModLogger.Warn("多人快速 SL：非客机收到确认请求，已忽略。");
            return;
        }

        if (clientService.NetClient?.HostNetId != senderId)
        {
            ModLogger.Warn($"多人快速 SL：收到非主机 {senderId} 的确认请求，已忽略。");
            return;
        }

        if (State.ActiveClientRequestId == message.RequestId || State.PendingClientSave?.RequestId == message.RequestId)
        {
            return;
        }

        if (Context.IsCombatStateSyncInProgress(runManager))
        {
            ModLogger.Warn("多人快速 SL：当前多人状态同步尚未完成，已拒绝主机请求。");
            Sender.SendClientVote(message.RequestId, approved: false);
            return;
        }

        if (State.ActiveClientRequestId.HasValue || State.PendingClientSave != null)
        {
            ModLogger.Warn("多人快速 SL：已有确认或存档接收请求正在处理，拒绝新的请求。");
            Sender.SendClientVote(message.RequestId, approved: false);
            return;
        }

        State.ActiveClientRequestId = message.RequestId;
        _ = RespondToHostRequestAsync(message);
    }

    public void HandleNativeRunSave(ClientLoadJoinResponseMessage message, ulong senderId)
    {
        // 普通加入大厅也使用同一原版消息。只有当前主机发来的已批准请求才属于热重载。
        if (State.PendingClientSave is not { ConnectedPlayerIds: null } transfer ||
            !Context.TryGetCurrentClientServiceForHost(senderId, out INetClientGameService? clientService))
        {
            return;
        }

        _ = TaskHelper.RunSafely(PrepareNativeRunSaveAsync(transfer, message, clientService, senderId));
    }

    private async Task PrepareNativeRunSaveAsync(
        ClientSaveTransfer transfer,
        ClientLoadJoinResponseMessage message,
        INetClientGameService clientService,
        ulong hostId)
    {
        RunState? prepared = null;
        try
        {
            ulong[] connectedPlayerIds = QuickSlLobbyCompat.GetSaveResponsePlayerIds(message);
            HashSet<ulong> roster = [.. connectedPlayerIds];
            if (roster.Count != connectedPlayerIds.Length || !roster.Contains(hostId) ||
                !roster.Contains(clientService.NetId) || message.serializableRun?.Players == null ||
                !roster.IsSubsetOf(message.serializableRun.Players.Select(player => player.NetId)) ||
                !roster.IsSubsetOf(Context.GetConnectedRunPlayerIds(RunManager.Instance, clientService)))
            {
                throw new InvalidDataException("原版存档响应中的在线名单与当前跑局不符。");
            }

            // 在异步准备前标记已收包，避免同一请求重复处理或提前执行。
            transfer.ConnectedPlayerIds = connectedPlayerIds;
            await controller.RunSave.MergeLocalPreFinishedRoomRewardsAsync(message.serializableRun, clientService);
            // 与原版客机续局一样，从消息中的同一个存档对象恢复模组附加的数据。
            prepared = RunState.FromSerializable(message.serializableRun);
        }
        catch (Exception ex)
        {
            ModLogger.Error($"多人快速 SL：准备原版联机存档失败，RequestId={transfer.RequestId}。", ex);
        }

        if (!ReferenceEquals(State.PendingClientSave, transfer))
        {
            return;
        }

        if (!Context.TryGetCurrentClientServiceForHost(hostId, out var currentService) ||
            !ReferenceEquals(currentService, clientService))
        {
            ClearClientRequest(transfer.RequestId);
            return;
        }

        transfer.RunSave = message.serializableRun;
        transfer.RunState = prepared;
        bool accepted = prepared != null;
        bool sent = Sender.TrySendClientMessage(clientService, new QuickSlSaveReceivedMessage
        {
            RequestId = transfer.RequestId,
            Accepted = accepted
        });
        if (!accepted || !sent)
        {
            ClearClientRequest(transfer.RequestId);
        }

        ModLogger.Info($"多人快速 SL：已收到原版联机存档，RequestId={transfer.RequestId}，准备成功={accepted}，回执已发送={sent}。");
    }

    public void HandleQuickSlExecute(QuickSlExecuteMessage message, ulong senderId)
    {
        if (!Sender.IsExecuteSenderValid(senderId))
        {
            ModLogger.Warn($"多人快速 SL：收到非法执行消息，Sender={senderId}，RequestId={message.RequestId}。");
            return;
        }

        if (State.PendingClientSave is not { ConnectedPlayerIds: { } connectedPlayerIds, RunSave: { } runSave, RunState: { } runState } transfer ||
            transfer.RequestId != message.RequestId)
        {
            ModLogger.Warn($"多人快速 SL：本机尚无该请求的就绪存档，忽略执行消息，RequestId={message.RequestId}。");
            return;
        }

        ClearClientRequest(message.RequestId);
        _ = Reloader.ExecuteLocalMultiplayerQuickSlAsync(message.RequestId, connectedPlayerIds, runSave, runState);
    }

    public void HandleQuickSlCancel(QuickSlCancelMessage message, ulong senderId)
    {
        if (!Sender.IsExecuteSenderValid(senderId))
        {
            return;
        }

        ClearClientRequest(message.RequestId);

        if (State.ClientLoadBarrierState?.RequestId == message.RequestId)
        {
            State.ClientLoadBarrierState.Cancel();
            State.ClientLoadBarrierState = null;
        }

        if (State.ClientRunBeginBarrierState?.RequestId == message.RequestId)
        {
            State.ClientRunBeginBarrierState.Cancel();
            State.ClientRunBeginBarrierState = null;
        }

        if (message.Reason == QuickSlCancelReason.Rejected)
        {
            _ = TaskHelper.RunSafely(QuickSlPopupService.ShowRejectedByPlayerAsync(
                message.RequestId,
                message.RelatedPlayerId,
                RunManager.Instance.NetService.Platform));
        }
        else
        {
            _ = TaskHelper.RunSafely(QuickSlPopupService.ShowQuickSlCanceledAsync(message.RequestId));
        }

        ModLogger.Warn($"多人快速 SL：主机取消了本次 SL，原因={message.Reason}。");
    }

    private void ClearClientRequest(uint requestId)
    {
        if (State.PendingClientSave?.RequestId == requestId)
        {
            State.PendingClientSave = null;
        }

        if (State.ActiveClientRequestId == requestId)
        {
            State.ActiveClientRequestId = null;
        }

        if (State.ClientInitiateState?.HostRequestId == requestId)
        {
            State.ClientInitiateState = null;
        }

        QuickSlPopupService.CloseWaiting(requestId);
    }

    private async Task RespondToHostRequestAsync(QuickSlRequestMessage message)
    {
        bool approved = false;

        try
        {
            if (!message.RequiresClientConfirmation)
            {
                approved = true;
            }
            else
            {
                approved = await QuickSlPopupService.ShowClientConfirmationAsync(
                    message.InitiatorPlayerId,
                    RunManager.Instance.NetService.Platform);
            }

            if (State.ActiveClientRequestId != message.RequestId)
            {
                ModLogger.Info($"多人快速 SL：确认请求 {message.RequestId} 已失效，不再发送回复。");
                return;
            }

            if (approved)
            {
                State.PendingClientSave = new ClientSaveTransfer(message.RequestId);
            }

            if (Sender.SendClientVote(message.RequestId, approved))
            {
                ModLogger.Info($"多人快速 SL：已向主机发送确认结果，Approved={approved}。");
            }
            else
            {
                ClearClientRequest(message.RequestId);
            }
        }
        catch (Exception ex)
        {
            ModLogger.Error("多人快速 SL：处理主机确认请求失败。", ex);
            if (State.ActiveClientRequestId == message.RequestId)
            {
                ClearClientRequest(message.RequestId);
                Sender.SendClientVote(message.RequestId, approved: false);
            }
        }
        finally
        {
            if (State.ActiveClientRequestId == message.RequestId)
            {
                State.ActiveClientRequestId = null;
            }
        }
    }
}
