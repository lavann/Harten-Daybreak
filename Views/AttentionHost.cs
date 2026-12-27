using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace Daybreak;

public partial class App
{
    private AttentionInbox? _inbox;
    private AttentionSnapshot _attention = AttentionSnapshot.Empty;
    private AttentionDetails? _attentionDetails;

    // The inbox spans all selected agents. Focusing Pulse on a workspace must
    // not conceal a decision elsewhere or change which reports are reviewed.
    private void RefreshAttention(bool pulseChanged = false, bool force = false)
    {
        var next = _profile.PulseThreads.Length == 0 ? AttentionSnapshot.Empty :
            (_inbox ??= new AttentionInbox(Profile.Folder)).Build(_allAgents, _profile);
        next = WithReplyStatus(next);
        next = _connections?.Include(next,_allAgents) ?? next;
        _notices.Observe(next, _profile, _allAgents);
        bool changed = force || next.Error != _attention.Error || next.CanUndo != _attention.CanUndo ||
            next.RestoreQuestion != _attention.RestoreQuestion ||
            next.Unavailable != _attention.Unavailable || !_attention.Items.SequenceEqual(next.Items);
        _attention = next;
        RefreshBriefing();
        _attentionDetails?.Update(next);
        if (changed)
        {
            _bar?.UpdateAttention(next);
            _start?.UpdateAttention(next);
        }
        if (force || (_profile.CommandCentre ? changed : pulseChanged))
            _board.ShowAgents(_profile, _snapshot, next);
        if (Desktop && _hosts.Count == _board.Groups.Length) SyncAgentHost();
    }

    private void SyncAgentHost()
    {
        if (_resize != null || _move != null || _terminating) return;
        var host = _hosts[Board.PulseIndex];
        bool show = _board.AgentTile.Visibility == Visibility.Visible;
        if (show == host.IsVisible) return;
        if (!show) { host.Hide(); OrderSurfaces(); return; }
        host.Place(DesktopRects()[Board.PulseIndex]);
        host.Show();
        OrderWidgets();
    }

    private void ShowAttention()
    {
        if (_attentionDetails is { } previous)
        {
            if (previous.WindowState == WindowState.Minimized) previous.WindowState = WindowState.Normal;
            previous.Activate();
            if (previous.ShowingAll) _notices.MarkAttentionRead();
            return;
        }
        var view = new AttentionDetails(DialogOwner, _profile.PulsePrivate);
        _attentionDetails = view;
        view.Closed += (_, _) => _attentionDetails = null;
        view.MarkReviewed = item => Review(item);
        view.AnswerRequested = AnswerQuestion;
        view.ReviewPermission=item=>_connections?.Review(view,item);
        view.OpenConnections=()=>_connections?.Show(view);
        view.AlreadyAnswered = item => ChangeAnswerVisibility(item, null);
        view.RestoreAnswered = key => ChangeAnswerVisibility(null, key);
        view.UndoReview = () => Review(null);
        view.OpenPulse = () =>
        {
            view.Close();
            ShowAllAgents();
            Dispatch("pulse");
        };
        view.Update(_attention);
        view.Show();
        view.Activate();
        _notices.MarkAttentionRead();
    }

    private void ChangeAnswerVisibility(AttentionItem? item, string? key)
    {
        if (_inbox == null || _profile.PulsePrivate || _answering || _dialogOpen || _terminating ||
            _attentionDetails is not { IsVisible: true } view) return;
        try
        {
            bool changed = item != null ? _inbox.AlreadyAnswered(_attention, item, false) :
                key != null && _inbox.RestoreAnswered(_attention, key, false);
            if (!changed) return;
            RefreshAttention();
            view.ReplyStatus(item == null ? "Question restored. Nothing was sent." :
                "Marked answered in Daybreak. Nothing was sent to Codex.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            view.ReplyStatus("Couldn’t save local question history. The list is unchanged.");
        }
    }

    private void Review(AttentionItem? item)
    {
        if (_inbox == null || _profile.PulsePrivate || _attentionDetails == null) return;
        try
        {
            if (item == null) _inbox.Undo(_profile.PulsePrivate);
            else if (!_inbox.Mark(_attention, item, _profile.PulsePrivate)) return;
            RefreshAttention();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(_attentionDetails, "Couldn’t save the review. Check attention.json in Daybreak’s settings folder. The list is unchanged.",
                "My Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
