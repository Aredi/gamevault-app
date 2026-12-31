using gamevault.Converter;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>The chat from the couch: the conversations, the last messages of one, an answer typed on the screen or ready made.</summary>
    public partial class CouchUserControl
    {
        private const int MessagesShown = 30;
        /// <summary>The conversation shown; null: none.</summary>
        private string? chatOpen;
        private List<ChatMessage> chatMessages = new();

        private void ListenToChat(bool listen)
        {
            ChatService.Instance.Changed -= ChatChanged;
            ChatService.Instance.MessageReceived -= ChatReceived;
            if (!listen)
                return;
            ChatService.Instance.Changed += ChatChanged;
            ChatService.Instance.MessageReceived += ChatReceived;
        }

        private static string ChatText()
        {
            int unread = ChatService.Instance.TotalUnread;
            return unread > 0 ? Loc.Plural(unread, "{0} message", "{0} messages") : Loc.T("Write to your friends");
        }

        /// <summary>A message read or received, somebody who comes: the home's tile and the list follow.</summary>
        private void ChatChanged()
        {
            if (!IsVisible || all.Count == 0)
                return;
            if (ChatService.Instance.IsAvailable != tiles.ContainsKey("chat"))
                Reshow();
            else if (tiles.TryGetValue("chat", out CouchTile? tile))
                tile.Subtitle = ChatText();
            if (MenuShown(CouchMenu.Chats))
                RebuildMenu();
        }

        private void ChatReceived(ChatMessage message)
        {
            if (message.ConversationId != chatOpen || !MenuShown(CouchMenu.Chat))
                return;
            KeepMessage(message);
            RebuildMenu();
            // Under the player's eyes: read
            if (message.SenderId != ChatService.Me)
                _ = ChatService.Instance.MarkReadAsync(message.ConversationId);
        }

        /// <summary>A message sent comes twice (the answer, then the live link): kept once.</summary>
        private void KeepMessage(ChatMessage message)
        {
            chatMessages.RemoveAll(m => m.Id == message.Id);
            chatMessages.Add(message);
        }

        private string ChatTitle(string id)
        {
            if (id == ChatService.NewsId)
                return Loc.T("Announcements");
            ChatConversation? conversation = ChatService.Instance.Of(id);
            if (conversation?.IsGroup == true)
                return conversation.Name ?? Loc.T("Group");
            string? name = users?.FirstOrDefault(u => u.ID != ChatService.Me && ChatService.DirectId(u.ID) == id)?.Username;
            return name ?? (conversation?.Last is { } last && last.SenderId != ChatService.Me ? last.SenderName : null) ?? Loc.T("Messages");
        }

        private static string ChatPreview(ChatMessage message) =>
            message.SenderId == ChatService.Me ? Loc.F("You: {0}", ChatPanelModel.Preview(message)) : ChatPanelModel.Preview(message);

        private async Task OpenChatsAsync()
        {
            ShowMenu(CouchMenu.Chats);
            await LoadPlayersAsync();
            if (MenuShown(CouchMenu.Chats))
                RebuildMenu();
        }

        private static List<ChatConversation> Conversations() => ChatService.Instance.Conversations.OrderByDescending(c => c.Unread > 0).ThenByDescending(c => c.ActiveAt).ToList();

        private CouchLine ConversationLine(ChatConversation c, Func<Task> run) => new()
        {
            Text = c.Unread > 0 ? $"{ChatTitle(c.Id)} ({c.Unread})" : ChatTitle(c.Id),
            Detail = c.Last != null ? ChatPreview(c.Last) : "",
            Opacity = c.Unread > 0 ? 1 : 0.8,
            Run = run,
        };

        /// <summary>The conversations, those with something to read first; then the friends not written to yet.</summary>
        private List<CouchLine> ChatsLines()
        {
            var conversations = Conversations();
            var lines = conversations.Select(c => ConversationLine(c, () => OpenChatAsync(c.Id))).ToList();
            lines.AddRange((users ?? Array.Empty<User>()).Where(u => u.ID != ChatService.Me && u.DeletedAt == null && conversations.All(c => c.Id != ChatService.DirectId(u.ID)))
                .Select(u => (User: u, Seen: PresenceConverter.Describe(u.ID)))
                .OrderBy(f => f.Seen.Rank).ThenBy(f => f.User.Username, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new CouchLine { Text = f.User.Username ?? "", Detail = f.Seen.Text, Opacity = f.Seen.Dot == null ? 0.55 : 0.8, Run = () => OpenChatAsync(ChatService.DirectId(f.User.ID)) }));
            if (lines.Count == 0)
                lines.Add(Line(Loc.T("Nobody to write to yet"), () => { }));
            lines.Add(Line(Loc.T("Back"), CloseMenu));
            return lines;
        }

        internal async Task OpenChatAsync(string id)
        {
            chatOpen = id;
            chatMessages = new();
            ShowMenu(CouchMenu.Chat);
            List<ChatMessage> read = await ChatService.Instance.MessagesAsync(id);
            // Another conversation meanwhile, or none any more
            if (chatOpen != id || !MenuShown(CouchMenu.Chat))
                return;
            // One received while they were read is among them, or newer
            foreach (ChatMessage live in chatMessages.Where(m => read.All(r => r.Id != m.Id)).ToList())
                read.Add(live);
            chatMessages = read;
            RebuildMenu();
            await ChatService.Instance.MarkReadAsync(id);
        }

        /// <summary>What to answer first, then the messages, the last one on top.</summary>
        private List<CouchLine> ChatLines()
        {
            var lines = new List<CouchLine>();
            if (chatOpen is not string id)
                return new List<CouchLine> { Line(Loc.T("Back"), CloseMenu) };
            // The announcements are the administrators'
            if (id != ChatService.NewsId || LoginManager.Instance.GetCurrentUser()?.Role == PERMISSION_ROLE.ADMIN)
            {
                lines.Add(new CouchLine { Text = Loc.T("Write a message"), Run = () => WriteAsync(id) });
                lines.Add(Line(Loc.T("A quick answer"), () => ShowMenu(CouchMenu.QuickReply)));
            }
            foreach (ChatMessage message in chatMessages.OrderByDescending(m => m.SentAt).Take(MessagesShown))
            {
                string? game = message.Deleted || message.Game is not { } shared ? null : shared.IsRetro ? $"retro:{shared.Platform}:{shared.Id}" : $"pc:{shared.Id}";
                bool mine = message.SenderId == ChatService.Me;
                lines.Add(new CouchLine
                {
                    Text = ChatPanelModel.Preview(message),
                    Detail = SaidBy(message),
                    Opacity = mine ? 0.75 : 1,
                    // A game shared, or an invitation: its screen
                    Run = () =>
                    {
                        if (game != null && all.Any(i => i.Key == game))
                        {
                            CloseMenu();
                            OpenGame(game);
                        }
                        return Task.CompletedTask;
                    },
                });
            }
            if (chatMessages.Count == 0)
                lines.Add(Line(Loc.T("No message yet. Say hello!"), () => { }));
            lines.Add(Line(Loc.T("Back"), () => ShowMenu(CouchMenu.Chats)));
            return lines;
        }

        private static string SaidBy(ChatMessage message) =>
            $"{(message.SenderId == ChatService.Me ? Loc.T("You") : message.SenderName)} · {RelativeDate.FormatMoment(message.SentAt.ToUniversalTime())}";

        private static string[] QuickReplies => new[] { Loc.T("On my way!"), Loc.T("Shall we play?"), Loc.T("In 10 minutes"), Loc.T("Later, I'm playing"), "GG", "👍" };

        private List<CouchLine> QuickReplyLines()
        {
            var lines = QuickReplies.Select(text => new CouchLine { Text = text, Run = () => SendAsync(text) }).ToList();
            lines.Add(Line(Loc.T("Back"), () => ShowMenu(CouchMenu.Chat)));
            return lines;
        }

        /// <summary>The client's own question, typed in with the mode's keyboard.</summary>
        private async Task WriteAsync(string id)
        {
            string? text = await App.Instance.MainWindow.ShowInputAsync(ChatTitle(id), "", new MetroDialogSettings { AffirmativeButtonText = "Send", NegativeButtonText = "Cancel" });
            if (!string.IsNullOrWhiteSpace(text) && chatOpen == id)
                await SendAsync(text.Trim());
        }

        private async Task SendAsync(string text)
        {
            if (chatOpen is not string id)
                return;
            ChatMessage sent = await ChatService.Instance.SendTextAsync(id, text);
            if (chatOpen != id)
                return;
            KeepMessage(sent);
            if (MenuShown(CouchMenu.QuickReply) || MenuShown(CouchMenu.Chat))
                ShowMenu(CouchMenu.Chat);
        }
    }
}
