using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabExplorer
{
    // During IME composition Text can be just the unselected suffix (or empty).
    // Recheck after the native edit has processed the result or cancellation.
    class WordTextBox : TextBox
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        protected static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, string value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        protected static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr value);

        internal bool Composing { get; private set; }
        internal event Action CompositionChanged;

        protected override void WndProc(ref Message m)
        {
            const int WM_IME_STARTCOMPOSITION = 0x010D, WM_IME_ENDCOMPOSITION = 0x010E;
            if (m.Msg == WM_IME_STARTCOMPOSITION)
            {
                Composing = true;
                if (CompositionChanged != null) CompositionChanged();
            }
            base.WndProc(ref m);
            if (m.Msg == WM_IME_ENDCOMPOSITION && !IsDisposed && !Disposing)
            {
                Composing = false;
                if (CompositionChanged != null) CompositionChanged();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Composing || e.Handled || ReadOnly || e.KeyData != (Keys.Control | Keys.Back)) return;
            // A plain EDIT inserts DEL for Ctrl+Backspace. Use its own Ctrl+Left
            // word boundary and make one undoable edit without touching the clipboard.
            e.SuppressKeyPress = true;
            if (SelectionLength == 0)
            {
                int end = SelectionStart;
                if (end == 0) return;
                SendMessage(Handle, 0x100, (IntPtr)Keys.Left, IntPtr.Zero);
                int start = SelectionStart;
                if (start >= end) return;
                Select(start, end - start);
            }
            SendMessage(Handle, 0xC2, (IntPtr)1, String.Empty); // EM_REPLACESEL
        }
    }

    sealed class SearchField : WordTextBox
    {
        internal sealed class ClearButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int x = Width / 2, y = Height / 2;
                int r = Math.Max(2, Math.Min(LogicalToDeviceUnits(4), y - 2));
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var pen = new Pen(ForeColor, Math.Max(1.4f, LogicalToDeviceUnits(1))))
                {
                    e.Graphics.DrawLine(pen, x - r, y - r, x + r, y + r);
                    e.Graphics.DrawLine(pen, x - r, y + r, x + r, y - r);
                }
            }
        }

        readonly Button reset = new ClearButton { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            TabStop = false, Visible = false, UseVisualStyleBackColor = false, Padding = Padding.Empty };
        readonly string cue, shortCue;
        internal Action ResetSearch;

        public SearchField(string hint, string compact, string clearName)
        {
            cue = hint;
            shortCue = compact;
            reset.AccessibleName = clearName;
            reset.FlatAppearance.BorderSize = 0;
            reset.Click += (s, e) => {
                if (ResetSearch != null) ResetSearch();
                else Clear();
                Focus();
            };
            Controls.Add(reset);
            TextChanged += (s, e) => { if (hasText != (TextLength != 0)) Fit(); };
            SizeChanged += (s, e) => Fit();
            FontChanged += (s, e) => Fit();
            HandleCreated += (s, e) => Fit();
        }

        // Only picker dialogs opt in. Keep text editing keys and IME input native.
        internal void NavigateResults(ListBox list)
        {
            KeyDown += (s, e) => {
                int step;
                switch (e.KeyData)
                {
                    case Keys.Up: step = -1; break;
                    case Keys.Down: step = 1; break;
                    case Keys.PageUp:
                    case Keys.PageDown:
                        int rows = Math.Max(1, list.ClientSize.Height / list.ItemHeight);
                        step = e.KeyCode == Keys.PageDown ? rows : -rows;
                        break;
                    default: return;
                }
                if (list.Items.Count > 0)
                    list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + step));
                e.SuppressKeyPress = true;
            };
        }
        internal static void KeepSelectionVisible(ListBox list, int rows)
        {
            if (list.SelectedIndex >= 0 && (list.SelectedIndex < list.TopIndex ||
                list.SelectedIndex >= list.TopIndex + rows))
                list.TopIndex = Math.Max(0, list.SelectedIndex - rows / 2);
        }

        bool hasText;
        void Fit()
        {
            if (!IsHandleCreated || Disposing || IsDisposed) return;
            hasText = TextLength != 0;
            int width = LogicalToDeviceUnits(21);
            reset.SetBounds(Math.Max(0, ClientSize.Width - width), 0, width, ClientSize.Height);
            reset.BackColor = BackColor;
            reset.ForeColor = ForeColor;
            reset.FlatAppearance.MouseOverBackColor = ExplorerColors.Selected;
            reset.Visible = hasText;
            // EM_SETMARGINS, EC_RIGHTMARGIN. Long queries scroll before reaching the clear button.
            SendMessage(Handle, 0xD3, (IntPtr)2, (IntPtr)((TextLength == 0 ? 1 : width + 2) << 16));
            if (TextLength == 0)
                SendMessage(Handle, 0x1501, (IntPtr)1,
                    TextRenderer.MeasureText(cue, Font).Width <= ClientSize.Width ? cue : shortCue);
        }
    }

    static class SearchTerms
    {
        internal static string[] Split(string text)
        {
            string term = (text ?? "").Trim();
            if (term.Length >= 2 && term[0] == '"' && term[term.Length - 1] == '"')
                return new[] { term.Substring(1, term.Length - 2) };
            return term.Split(new[] { ' ', '　', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        internal static Func<string, bool> NameFilter(string text)
        {
            // Only group extension masks. A semicolon is legal in ordinary Windows filenames.
            string term=(text??"").Trim();
            if(term.Contains("*.") && (term.Contains(";") || term.Contains("；")))
                term=System.Text.RegularExpressions.Regex.Replace(term,@"(\*\.[^;；\s]+)\s*[;；]\s*(?=\*\.)","$1;");
            var words = Split(term);
            var alternatives = new string[words.Length][];
            for(int i=0;i<words.Length;i++)
            {
                string word=words[i];
                if(!word.Contains("*") && !word.Contains("?"))continue;
                string[] parts=word.Split(';','；');
                alternatives[i]=Array.TrueForAll(parts,p=>p.StartsWith("*.",StringComparison.Ordinal) && p.Length>2)
                    ? parts : new[]{word};
            }
            return name => {
                for (int i = 0; i < words.Length; i++)
                {
                    if(alternatives[i]==null)
                    {
                        if(name.IndexOf(words[i],StringComparison.CurrentCultureIgnoreCase)<0)return false;
                        continue;
                    }
                    bool matched=false;
                    foreach(string pattern in alternatives[i])
                        if(Glob(name,pattern)){matched=true;break;}
                    if(!matched)return false;
                }
                return true;
            };
        }

        // Never let a wildcard split a surrogate pair or take a combining mark
        // from the previous character. Leave the usual *.ext path allocation-free.
        static bool Combining(string text, int at)
        {
            if (text[at] < 0x300) return false;
            var category = CharUnicodeInfo.GetUnicodeCategory(text, at);
            return category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.SpacingCombiningMark ||
                   category == UnicodeCategory.EnclosingMark;
        }

        static int NextCharacter(string text, int at)
        {
            do { at += Char.IsSurrogatePair(text, at) ? 2 : 1; }
            while (at < text.Length && Combining(text, at));
            return at;
        }

        // Match the whole filename when wildcard syntax is used. No disk enumeration or regex.
        static bool Glob(string name, string pattern)
        {
            if (pattern == "*.*") return true;
            bool single = pattern.IndexOf('?') >= 0;
            int i = 0, j = 0, star = -1, retry = 0;
            while (i < name.Length)
            {
                if (j < pattern.Length && pattern[j] == '*') { star = j++; retry = i; }
                else if (j < pattern.Length && pattern[j] == '?' && (i == 0 || !Combining(name, i)))
                {
                    i = NextCharacter(name, i);
                    j++;
                }
                else if (j < pattern.Length && Char.ToUpperInvariant(pattern[j]) == Char.ToUpperInvariant(name[i]))
                { i++; j++; }
                else if (star >= 0)
                {
                    j = star + 1;
                    retry = single ? NextCharacter(name, retry) : retry + 1;
                    i = retry;
                }
                else return false;
            }
            while (j < pattern.Length && pattern[j] == '*') j++;
            return j == pattern.Length;
        }
    }
}
