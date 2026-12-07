namespace Zainypix;

internal sealed class KeyboardShortcutsDialog : Form
{
    private static readonly Color PanelColor = Color.FromArgb(45, 45, 61);
    private static readonly Color ButtonColor = Color.FromArgb(39, 39, 53);
    private KeyboardShortcutConfiguration configuration;
    private readonly Func<KeyboardShortcutConfiguration, bool> apply;
    private readonly Func<KeyboardShortcutConfiguration?> import;
    private readonly Action<KeyboardShortcutConfiguration> export;
    private readonly TextBox search = new();
    private readonly ComboBox category = new();
    private readonly DataGridView commands = new();

    internal KeyboardShortcutsDialog(
        KeyboardShortcutConfiguration configuration,
        Func<KeyboardShortcutConfiguration, bool> apply,
        Func<KeyboardShortcutConfiguration?> import,
        Action<KeyboardShortcutConfiguration> export)
    {
        this.configuration = configuration.Clone();
        this.apply = apply;
        this.import = import;
        this.export = export;

        Text = "Keyboard Shortcuts";
        BackColor = Color.FromArgb(32, 32, 46);
        ForeColor = Color.FromArgb(230, 230, 240);
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(700, 440);
        ClientSize = new Size(850, 570);
        ShowInTaskbar = false;
        KeyPreview = true;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 4,
            BackColor = BackColor
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var heading = new Label
        {
            Text = "Customize commands and manage shortcut backups.",
            AutoSize = true,
            ForeColor = ForeColor,
            Margin = new Padding(2, 0, 0, 9)
        };
        layout.Controls.Add(heading, 0, 0);

        var filters = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            Height = 34,
            Margin = new Padding(0, 0, 0, 8)
        };
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        search.Dock = DockStyle.Fill;
        search.PlaceholderText = "Search commands...";
        search.BackColor = ButtonColor;
        search.ForeColor = ForeColor;
        search.Margin = new Padding(0, 0, 8, 0);
        category.DropDownStyle = ComboBoxStyle.DropDownList;
        category.Dock = DockStyle.Fill;
        category.BackColor = ButtonColor;
        category.ForeColor = ForeColor;
        category.Items.Add("All Categories");
        category.Items.AddRange(ShortcutCommandRegistry.Commands.Select(command => command.Category)
            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).Cast<object>().ToArray());
        category.SelectedIndex = 0;
        filters.Controls.Add(search, 0, 0);
        filters.Controls.Add(category, 1, 0);
        layout.Controls.Add(filters, 0, 1);

        commands.Dock = DockStyle.Fill;
        commands.ReadOnly = true;
        commands.AllowUserToAddRows = false;
        commands.AllowUserToDeleteRows = false;
        commands.AllowUserToResizeRows = false;
        commands.MultiSelect = false;
        commands.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        commands.RowHeadersVisible = false;
        commands.AutoGenerateColumns = false;
        commands.BackgroundColor = PanelColor;
        commands.GridColor = Color.FromArgb(70, 70, 86);
        commands.BorderStyle = BorderStyle.FixedSingle;
        commands.DefaultCellStyle.BackColor = PanelColor;
        commands.DefaultCellStyle.ForeColor = ForeColor;
        commands.DefaultCellStyle.SelectionBackColor = Color.FromArgb(45, 93, 160);
        commands.DefaultCellStyle.SelectionForeColor = Color.White;
        commands.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(43, 43, 59);
        commands.ColumnHeadersDefaultCellStyle.ForeColor = ForeColor;
        commands.EnableHeadersVisualStyles = false;
        commands.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Category",
            Width = 125,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        commands.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Command",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        commands.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Shortcut",
            Width = 180,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        commands.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Context",
            Width = 105,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        commands.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                ChangeSelectedShortcut();
        };
        layout.Controls.Add(commands, 0, 2);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = new Padding(0, 10, 0, 0)
        };
        Button CreateActionButton(string text, string name, Action action)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                BackColor = ButtonColor,
                ForeColor = ForeColor,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(2),
                AccessibleName = name
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(75, 75, 92);
            button.Click += (_, _) => action();
            return button;
        }
        footer.Controls.Add(CreateActionButton("Change", "Change shortcut", ChangeSelectedShortcut));
        footer.Controls.Add(CreateActionButton("Clear Shortcut", "Clear shortcut", ClearSelectedShortcut));
        footer.Controls.Add(CreateActionButton("Restore Defaults", "Restore default shortcuts", RestoreDefaults));
        footer.Controls.Add(CreateActionButton("Import Shortcuts", "Import shortcuts", ImportShortcuts));
        footer.Controls.Add(CreateActionButton("Export / Backup Shortcuts", "Export shortcut backup",
            () => export(configuration.Clone())));
        footer.Controls.Add(CreateActionButton("Done", "Close keyboard shortcuts", Close));
        layout.Controls.Add(footer, 0, 3);

        Controls.Add(layout);
        AcceptButton = footer.Controls.OfType<Button>().Last();
        search.TextChanged += (_, _) => RefreshCommands();
        category.SelectedIndexChanged += (_, _) => RefreshCommands();
        RefreshCommands();
    }

    private void RefreshCommands(string? preferredCommandId = null)
    {
        commands.Rows.Clear();
        string query = search.Text.Trim();
        string selectedCategory = category.SelectedItem as string ?? "All Categories";
        foreach (ShortcutCommandDefinition command in ShortcutCommandRegistry.Commands)
        {
            if (selectedCategory != "All Categories" && command.Category != selectedCategory)
                continue;
            if (query.Length != 0 &&
                !command.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !command.Category.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !command.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            int row = commands.Rows.Add(command.Category, command.Name,
                configuration.GetBinding(command.Id)?.DisplayText ?? "—", command.Context);
            commands.Rows[row].Tag = command.Id;
            if (command.Id == preferredCommandId || preferredCommandId is null && row == 0)
                commands.Rows[row].Selected = true;
        }
    }

    private ShortcutCommandDefinition? SelectedCommand()
    {
        if (commands.SelectedRows.Count == 0 ||
            commands.SelectedRows[0].Tag is not string commandId)
            return null;
        return ShortcutCommandRegistry.TryGet(commandId, out ShortcutCommandDefinition command)
            ? command
            : null;
    }

    private void ChangeSelectedShortcut()
    {
        ShortcutCommandDefinition? command = SelectedCommand();
        if (command is null) return;
        using var capture = new CaptureShortcutDialog(command.Name, configuration.GetBinding(command.Id));
        if (capture.ShowDialog(this) != DialogResult.OK) return;
        if (capture.WasCleared)
        {
            if (MessageBox.Show(this, $"Clear the shortcut for {command.Name}?",
                "Clear Shortcut", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            ApplyBinding(command, null, alreadyConfirmed: true);
            return;
        }
        ApplyBinding(command, capture.Binding);
    }

    private void ClearSelectedShortcut()
    {
        ShortcutCommandDefinition? command = SelectedCommand();
        if (command is null || configuration.GetBinding(command.Id) is null) return;
        if (MessageBox.Show(this, $"Clear the shortcut for {command.Name}?",
            "Clear Shortcut", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        ApplyBinding(command, null, alreadyConfirmed: true);
    }

    private void ApplyBinding(
        ShortcutCommandDefinition command, KeyboardShortcutBinding? binding, bool alreadyConfirmed = false)
    {
        KeyboardShortcutConfiguration candidate = configuration.Clone();
        if (!candidate.TrySetBinding(command.Id, binding, out ShortcutCommandDefinition? conflict,
            out string error))
        {
            if (conflict is null)
            {
                MessageBox.Show(this, error, "Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(this,
                $"{error}\n\nReplace the shortcut assigned to {conflict.Name}?",
                "Shortcut Conflict", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            if (!candidate.TrySetBinding(conflict.Id, null, out _, out _) ||
                !candidate.TrySetBinding(command.Id, binding, out _, out error))
            {
                MessageBox.Show(this, error, "Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        string proposed = binding?.DisplayText ?? "no shortcut";
        if (!alreadyConfirmed && MessageBox.Show(this,
            $"Assign {proposed} to {command.Name}?",
            "Confirm Shortcut", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        if (!apply(candidate)) return;
        configuration = candidate;
        RefreshCommands(command.Id);
    }

    private void RestoreDefaults()
    {
        if (MessageBox.Show(this,
            "Replace the current shortcut configuration with Zainypix's default shortcuts?",
            "Restore Defaults", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        KeyboardShortcutConfiguration defaults = KeyboardShortcutConfiguration.CreateDefaults();
        if (!apply(defaults)) return;
        configuration = defaults;
        RefreshCommands();
    }

    private void ImportShortcuts()
    {
        KeyboardShortcutConfiguration? imported = import();
        if (imported is null || !apply(imported)) return;
        configuration = imported;
        RefreshCommands();
        MessageBox.Show(this, "The shortcut backup was imported and saved.",
            "Import Keyboard Shortcuts", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private sealed class CaptureShortcutDialog : Form
    {
        private readonly Label instruction;
        private readonly Button assign;
        internal KeyboardShortcutBinding? Binding { get; private set; }

        internal CaptureShortcutDialog(string commandName, KeyboardShortcutBinding? current)
        {
            Text = "Change Shortcut";
            BackColor = Color.FromArgb(32, 32, 46);
            ForeColor = Color.FromArgb(230, 230, 240);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(390, 175);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;

            instruction = new Label
            {
                Text = $"Press the new shortcut for {commandName}.",
                AutoSize = true,
                Location = new Point(16, 18),
                ForeColor = ForeColor
            };
            var captured = new Label
            {
                Text = current?.DisplayText ?? "Press a key combination...",
                AutoSize = true,
                Location = new Point(16, 56),
                ForeColor = ForeColor
            };
            assign = CreateButton("Assign");
            assign.Location = new Point(16, 115);
            assign.Enabled = false;
            assign.Click += (_, _) =>
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            var clear = CreateButton("Clear Shortcut");
            clear.Location = new Point(110, 115);
            clear.Click += (_, _) =>
            {
                Binding = null;
                WasCleared = true;
                DialogResult = DialogResult.OK;
                Close();
            };
            var cancel = CreateButton("Cancel");
            cancel.Location = new Point(260, 115);
            cancel.Click += (_, _) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.AddRange([instruction, captured, assign, clear, cancel]);
            AcceptButton = assign;
            CancelButton = cancel;
            KeyDown += (_, e) =>
            {
                Keys primary = e.KeyCode;
                if (primary == Keys.Escape && e.Modifiers == Keys.None)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }
                if (!KeyboardShortcutBinding.TryCreate(e.KeyData, out KeyboardShortcutBinding binding,
                    out string error))
                {
                    captured.Text = error;
                    assign.Enabled = false;
                }
                else
                {
                    Binding = binding;
                    captured.Text = binding.DisplayText;
                    assign.Enabled = true;
                }
                e.SuppressKeyPress = true;
            };
        }

        internal bool WasCleared { get; private set; }

        private static Button CreateButton(string text) => new()
        {
            Text = text,
            AutoSize = true,
            BackColor = Color.FromArgb(39, 39, 53),
            ForeColor = Color.FromArgb(230, 230, 240),
            FlatStyle = FlatStyle.Flat
        };
    }
}
