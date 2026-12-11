namespace DevicesBatteryManager.Ui;

/// <summary>Small dialog to rename a device. Empty text goes back to the device's own name.</summary>
public sealed class RenameForm : Form
{
    readonly TextBox _box = new() { Dock = DockStyle.Top };

    RenameForm(string current, string original)
    {
        Text = "Renomear dispositivo";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(340, 118);
        Padding = new Padding(12);

        var label = new Label
        {
            Text = $"Nome original: {original}\nDeixe vazio para voltar ao nome original.",
            Dock = DockStyle.Top,
            Height = 40,
        };
        _box.Text = current;

        var ok = new Button { Text = "Salvar", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Width = 90 };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 36,
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        Controls.Add(buttons);
        Controls.Add(_box);
        Controls.Add(label);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    /// <summary>Returns the new name ("" to reset), or null when cancelled.</summary>
    public static string? Ask(string current, string original)
    {
        using var form = new RenameForm(current, original);
        form.Shown += (_, _) => { form.Activate(); form._box.SelectAll(); form._box.Focus(); };
        return form.ShowDialog() == DialogResult.OK ? form._box.Text.Trim() : null;
    }
}
