using System.Drawing;
using System.Windows.Forms;
using RustPixel.Core;

namespace RustPixel.UI
{
    // Single-line prompt for settings and feature names (GitHub username, AI
    // provider values, API keys, hotkeys, labels) on the shared glass dialog.
    public sealed class TextPromptForm : GlassDialogForm
    {
        private readonly string _description;
        private readonly RectangleF _well;
        private readonly TextBox _input;
        private string _result;

        private TextPromptForm(GlobalAppState state, string title, string description, string initial, bool secret)
            : base(state, title, "", 440, 240)
        {
            _description = description ?? "";
            _well = new RectangleF(24, 142, 392, 42);
            _input = AddInput(_well, initial ?? "", secret: secret);
        }

        protected override void PaintBody()
        {
            Renderer.DrawTextStr(_description, new RectangleF(24, 90, 392, 48), 10.2f, false, Theme.TextMuted, noWrap: false);
            DrawInputWell(_well, _input.Focused);
            DrawButton("prompt-save", new RectangleF(Width - 24 - 104, 194, 104, 32), "Save", true, Accept, "Save");
            DrawButton("prompt-cancel", new RectangleF(Width - 24 - 104 - 8 - 88, 194, 88, 32), "Cancel", false, OnCancelAction, "Cancel");
        }

        protected override void OnPrimaryAction() => Accept();

        private void Accept()
        {
            _result = _input.Text ?? "";
            DialogResult = DialogResult.OK;
            Close();
        }

        public static string Ask(GlobalAppState state, string title, string description, string initial)
        {
            using var form = new TextPromptForm(state, title, description, initial, secret: false);
            return form.ShowDialog() == DialogResult.OK ? form._result : null;
        }

        public static string AskSecret(GlobalAppState state, string title, string description, string initial = "")
        {
            using var form = new TextPromptForm(state, title, description, initial, secret: true);
            return form.ShowDialog() == DialogResult.OK ? form._result : null;
        }
    }
}
