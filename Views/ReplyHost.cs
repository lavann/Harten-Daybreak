using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Daybreak;

public partial class App
{
    internal const string DeliveryHint = "Codex will queue your answer in this chat. It can resume work using the chat’s model and permissions. Closed chats may wait until reopened.";
    private ReplyLedger? _replies;
    private (string ThreadId, string Key)? _lastSend;
    private bool _answering;

    private AttentionSnapshot WithReplyStatus(AttentionSnapshot snapshot)
    {
        if (_profile.PulsePrivate) return snapshot;
        if (_lastSend is { } last && snapshot.Error == null && _allAgents.Agents.Any(a =>
            a.Id == last.ThreadId && a.Status != "Unknown" && !a.QuestionCheckIncomplete &&
            !a.Questions.Any(q => q.Key == last.Key)))
        {
            _lastSend = null;
            _attentionDetails?.ReplyStatus("This question is no longer pending in Codex.");
        }
        if (!snapshot.Items.Any(i => i.CanAnswer)) return snapshot;
        var ledger = _replies ??= new ReplyLedger(Profile.Folder);
        return ApplyReplyStatus(snapshot,ledger);
    }

    internal static AttentionSnapshot ApplyReplyStatus(AttentionSnapshot snapshot,ReplyLedger ledger)
    {
        return snapshot with
        {
            Items = snapshot.Items.Select(item => item.CanAnswer ? item with
            {
                CanAnswer = !ledger.ReadOnly,
                Delivery = ledger.Status(item)
            } : item).ToArray(),
            Error = ledger.ReadOnly ? "Reply history is unavailable. Answer in Codex." : snapshot.Error
        };
    }

    private void OpenQuestion(string agent, string key)
    {
        if (_dialogOpen || _answering || _terminating || _profile.PulsePrivate || _start?.Busy == true) return;
        if (key.StartsWith("permission:",StringComparison.Ordinal) && Guid.TryParseExact(key[11..],"N",out var ticket))
        {
            var request=_attention.Items.FirstOrDefault(i=>i.Agent.Id==agent && i.PermissionId==ticket);
            if (request==null) return;
            Dispatch("attention");
            if (_attentionDetails is { IsVisible:true } details && details.RevealBriefingItem(request))
                _connections?.Review(details,request);
            return;
        }
        var question = _attention.Items.SingleOrDefault(i => i.Agent.Id == agent && i.QuestionKey == key && i.CanAnswer);
        if (question == null) return;
        Dispatch("attention");
        if (_attentionDetails?.IsVisible == true && _attentionDetails.RevealQuestion(question))
            AnswerQuestion(question);
    }

    private async void AnswerQuestion(AttentionItem item)
    {
        if (_answering || _dialogOpen || _terminating || _profile.PulsePrivate ||
            _attentionDetails is not { IsVisible: true } view || !item.CanAnswer || !_attention.Items.Contains(item) ||
            _replies is not { ReadOnly: false } ledger) return;
        _answering = _dialogOpen = true;
        _lastSend = null;
        bool Current() => view == _attentionDetails && view.IsVisible && !_terminating &&
            !_profile.PulsePrivate && _attention.Items.Contains(item);
        try
        {
            await DeliverAnswer(item,view,_profile,Profile.Folder,ledger,Current,
                target=>_lastSend=(item.Agent.Id,target.Key));
        }
        finally
        {
            _answering = _dialogOpen = false;
            if (!_terminating)
            {
                RefreshAttention();
                _nextPulse = DateTimeOffset.MinValue;
                RefreshAgents();
            }
        }
    }

    internal static async Task DeliverAnswer(AttentionItem item,AttentionDetails view,Profile profile,
        string? folder,ReplyLedger ledger,Func<bool> current,Action<ReplyTarget>? queued=null)
    {
        string home=AgentPulse.LocalHome;
        bool Current()=>current() && !profile.PulsePrivate && !ledger.ReadOnly && item.CanAnswer &&
            item.PermissionId==null && view.IsVisible;
        async Task<ReplyTarget?> Check()
        {
            if (!Current()) return null;
            var result = await Task.Run(() => QuestionReply.Find(home, folder, item, profile));
            return Current() ? result : null;
        }

        try
        {
            view.ReplyStatus("Checking this question…");
            var target = await Check();
            if (target == null)
            {
                view.ReplyStatus("This question can’t be verified. Check the latest conversation in Codex.");
                return;
            }
            bool checking = ledger.Status(item) != ReplyState.None;
            string? draft = null;
            if (!checking)
            {
                view.ReplyStatus("");
                var composer = new QuestionComposer(view, item.Agent.Name, target, "", DeliveryHint);
                if (composer.ShowDialog() != true) return;
                draft = composer.Answer;
                if (!Current())
                {
                    view.ReplyStatus("The question changed. Nothing was sent.");
                    return;
                }
            }

            view.ReplyStatus(checking ? "Checking the Codex queue…" : "Verifying the conversation and sending…");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var rpc = await Task.Run(() => new CodexProcess(home));
            QueueResult result;
            try
            {
                result = await CodexQueue.Exchange(rpc, home, target, draft, Check,
                    () => ledger.Set(item, ReplyState.Unconfirmed), timeout.Token);
            }
            finally { await Task.Run(rpc.Dispose); }

            if (result is QueueResult.Accepted or QueueResult.AlreadyQueued)
            {
                queued?.Invoke(target);
                ledger.Set(item, ReplyState.Queued);
            }
            if (result == QueueResult.NotFound && Current())
            {
                // A queue can empty before its owning runtime appends the new message.
                // Retry is a separate explicit decision and never resubmits a saved draft.
                if (MessageBox.Show(view, "Codex no longer lists this answer in its queue. It may still be processing it. " +
                    "If you have confirmed it was removed, you can enable Answer again. No message will be sent now.\n\nEnable Answer again?",
                    "Check delivery", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    ledger.Set(item, ReplyState.None);
                else ledger.Set(item, ReplyState.Unconfirmed);
            }
            view.ReplyStatus(result switch
            {
                QueueResult.Accepted => "Codex queued your answer. The question stays here until the chat records it.",
                QueueResult.AlreadyQueued => "An answer is already queued in Codex. No duplicate was sent.",
                QueueResult.Changed => "The question changed or was answered elsewhere. Nothing was sent.",
                QueueResult.Unconfirmed => "Delivery could not be confirmed. Check the queue before trying again.",
                QueueResult.NotFound => "The queue no longer contains this answer. Check the chat for delivery.",
                _ => "Couldn’t verify the Codex queue. Nothing was sent. You can open the conversation in Codex."
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            view.ReplyStatus(ledger.Status(item) == ReplyState.None
                ? "Couldn’t connect to the local Codex app or save reply status. Nothing was sent."
                : "Couldn’t confirm the delivery status. Check the queue or open Codex.");
        }
    }
}
