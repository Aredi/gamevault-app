using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using GameVault.Core.Couch;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace gamevault.UserControls
{
    internal sealed class CouchKey : ViewModelBase
    {
        private string text = "";
        public string Text { get => text; set { text = value; OnPropertyChanged(); } }
        /// <summary>Drawn: Android's fonts have none of these three signs.</summary>
        public Geometry? Icon => IconOf(Text);
        internal static Geometry? IconOf(string key) => key switch
        {
            CouchKeyboard.Erase => Geometry.Parse("M22,3H7C6.31,3 5.77,3.35 5.41,3.88L0,12L5.41,20.11C5.77,20.64 6.31,21 7,21H22A2,2 0 0,0 24,19V5A2,2 0 0,0 22,3M19,15.59L17.59,17L14,13.41L10.41,17L9,15.59L12.59,12L9,8.41L10.41,7L14,10.59L17.59,7L19,8.41L15.41,12Z"),
            CouchKeyboard.Space => Geometry.Parse("M20,9V13H4V9H2V15H22V9Z"),
            CouchKeyboard.Shift => Geometry.Parse("M15,18V12H17.17L12,6.83L6.83,12H9V18H15M12,4L22,14H17V20H7V14H2L12,4Z"),
            _ => null,
        };
        private bool isSelected;
        public bool IsSelected { get => isSelected; set { if (isSelected != value) { isSelected = value; OnPropertyChanged(); } } }
    }

    /// <summary>
    /// The keyboard of the living-room mode, typed with a gamepad: the search's (letters and digits) and the one of the
    /// client's text boxes (both cases and a few signs).
    /// </summary>
    public partial class CouchKeyboard : UserControl
    {
        internal const string Erase = "⌫", Space = "␣", Done = "OK", Shift = "⇧", Signs2 = "é!?", Abc = "abc";
        private const int Columns = 10;
        private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ", Digits = "0123456789", Signs = ".-_@";
        /// <summary>The other page of the text keyboard, key for key: the accents, then the signs.</summary>
        private const string Accents = "ÉÈÊËÀÂÄÇÙÛÜÎÏÔÖÑ", More = "!?,;:'\"()/+*=&%#$€<>";

        internal List<CouchKey> Keys { get; private set; } = new();
        /// <summary>A key was typed: a character, or <see cref="Erase"/>, <see cref="Space"/>, <see cref="Done"/>.</summary>
        internal event Action<string>? Typed;
        private int key;
        private bool upper = true;
        private bool cases;
        private bool others;

        public CouchKeyboard()
        {
            InitializeComponent();
            // A mouse or a remote that points
            Tapped += (_, e) =>
            {
                if ((e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<CouchKey>().FirstOrDefault() is CouchKey pointed)
                {
                    Select(Keys.IndexOf(pointed));
                    Press(pointed.Text);
                    e.Handled = true;
                }
            };
        }

        /// <param name="text">Both cases and a few signs (a name, an address); else letters and digits (the search).</param>
        internal void Open(bool text)
        {
            cases = text;
            upper = !text;
            others = false;
            IEnumerable<string> keys = Letters.Select(c => (upper ? c : char.ToLowerInvariant(c)).ToString()).Concat(Digits.Select(c => c.ToString()));
            if (text)
                keys = keys.Concat(Signs.Select(c => c.ToString())).Append(Shift).Append(Signs2);
            Keys = keys.Concat(new[] { Space, Erase, Done }).Select(k => new CouchKey { Text = k }).ToList();
            uiKeys.ItemsSource = Keys;
            Select(0);
        }

        /// <summary>What is typed so far, or what to type while nothing is.</summary>
        internal void Show(string text, bool placeholder = false)
        {
            uiText.Text = text;
            uiText.Opacity = placeholder ? 0.5 : 1;
        }

        internal string Shown => uiText.Text ?? "";
        internal int Selected => key;

        private void Select(int to)
        {
            key = Math.Clamp(to, 0, Math.Max(0, Keys.Count - 1));
            for (int i = 0; i < Keys.Count; i++)
                Keys[i].IsSelected = i == key;
        }

        /// <summary>The cross moves over the keys, A types the one selected, X erases, Y is the space.</summary>
        internal void Handle(CouchCommand command)
        {
            switch (command)
            {
                case CouchCommand.Left when key % Columns > 0: Select(key - 1); break;
                case CouchCommand.Right when key % Columns < Columns - 1: Select(key + 1); break;
                case CouchCommand.Up when key >= Columns: Select(key - Columns); break;
                // The last row is shorter: under its end, its last key
                case CouchCommand.Down when key / Columns < (Keys.Count - 1) / Columns: Select(key + Columns); break;
                case CouchCommand.Accept: Press(Keys[key].Text); break;
                case CouchCommand.View: Typed?.Invoke(Erase); break;
                case CouchCommand.Search: Typed?.Invoke(Space); break;
            }
        }

        private void Press(string text)
        {
            if (text is not (Shift or Signs2 or Abc))
            {
                Typed?.Invoke(text);
                return;
            }
            if (text == Shift)
                upper = !upper;
            else
                others = !others;
            // The same keys, with the other page's or the other case's characters
            string letters = others ? Accents + More[..(Letters.Length - Accents.Length)] : Letters;
            string digits = others ? More[(Letters.Length - Accents.Length)..] : Digits;
            for (int i = 0; i < Letters.Length; i++)
                Keys[i].Text = (upper ? letters[i] : char.ToLowerInvariant(letters[i])).ToString();
            for (int i = 0; i < Digits.Length; i++)
                Keys[Letters.Length + i].Text = digits[i].ToString();
            Keys.First(k => k.Text is Signs2 or Abc).Text = others ? Abc : Signs2;
        }
    }
}
