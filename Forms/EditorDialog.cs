using ICSharpCode.TextEditor;
using SkiaMapper.Controls;
using SkiaMapper.Models;
using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace SkiaMapper.Forms;

public class EditorDialog : Form {
    private TextEditorControl textEditor = null!;
    private Button btnSaveAs = null!;
    private Button btnSave = null!;
    private Button btnCancel = null!;
    private FunctoidInstance? targetInstance;
    private SkiaMapperControl? parentControl;

    /// <summary>
    /// Gets or sets the script or text content of the editor.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ScriptContent {
        get => textEditor?.Text ?? string.Empty;
        set {
            if (textEditor != null) {
                textEditor.Text = value;
            }
        }
    }

    /// <summary>
    /// Gets the file path chosen when the user used Save As, if any.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SavedAsFilePath { get; private set; }

    /// <summary>
    /// Constructor for plain text / XML schema editing.
    /// </summary>
    public EditorDialog(string initialContent, string title) {
        InitializeEditor(title, initialContent);
    }

    /// <summary>
    /// Constructor for FunctoidInstance script editing.
    /// </summary>
    public EditorDialog(FunctoidInstance instance, SkiaMapperControl control) {
        targetInstance = instance;
        parentControl = control;
        InitializeEditor($"Configure Script Block: {instance.CustomMethodName}", instance.CustomScriptBody ?? string.Empty);
    }

    private void InitializeEditor(string title, string content) {
        Text = title;
        Width = 700;
        Height = 500;
        StartPosition = FormStartPosition.CenterParent;

        // 1. Initialize ICSharpCode TextEditorControl
        textEditor = new TextEditorControl {
            Dock = DockStyle.Fill,
            Text = content,
            ShowLineNumbers = true,
            IsReadOnly = false
        };

        // 2. Set Syntax Highlighting to C# (or XML based on title)
        string highlightStrategy = title.Contains("XML", StringComparison.OrdinalIgnoreCase) ? "XML" : "C#";
        textEditor.Document.HighlightingStrategy =
            ICSharpCode.TextEditor.Document.HighlightingStrategyFactory.CreateHighlightingStrategy(highlightStrategy);

        // 3. Add Custom Context Menu Items
        var editorContextMenu = textEditor.ContextMenuStrip ?? new ContextMenuStrip();

        var formatScriptItem = new ToolStripMenuItem("Format Script Block");
        formatScriptItem.Click += FormatScriptItem_Click;
        editorContextMenu.Items.Add(formatScriptItem);

        textEditor.ContextMenuStrip = editorContextMenu;

        // 4. Bottom Action Panel
        var panelBottom = new FlowLayoutPanel {
            Dock = DockStyle.Bottom,
            Height = 45,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(10, 7, 10, 7),
            BackColor = Color.FromArgb(240, 243, 248)
        };

        btnCancel = new Button {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Width = 90,
            Height = 30,
            Margin = new Padding(6, 0, 0, 0)
        };

        btnSave = new Button {
            Text = "Save & Apply",
            DialogResult = DialogResult.OK,
            Width = 100,
            Height = 30,
            Margin = new Padding(6, 0, 0, 0)
        };
        btnSave.Click += BtnSave_Click;

        btnSaveAs = new Button {
            Text = "Save As...",
            Width = 95,
            Height = 30,
            Margin = new Padding(0)
        };
        btnSaveAs.Click += BtnSaveAs_Click;

        panelBottom.Controls.Add(btnCancel);
        panelBottom.Controls.Add(btnSave);
        panelBottom.Controls.Add(btnSaveAs);

        // Add bottom panel before Fill-docked editor so Fill occupies only remaining space
        Controls.Add(panelBottom);
        Controls.Add(textEditor);
    }

    private void FormatScriptItem_Click(object? sender, EventArgs e) {
        MessageBox.Show(this, "Script formatting helper invoked.", "Format Script", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void BtnSaveAs_Click(object? sender, EventArgs e) {
        bool isXml = Text.Contains("XML", StringComparison.OrdinalIgnoreCase);
        using var sfd = new SaveFileDialog {
            Title = "Save As",
            Filter = isXml
                ? "XML Files (*.xml)|*.xml|XSD Schemas (*.xsd)|*.xsd|All Files (*.*)|*.*"
                : "C# Script Files (*.cs)|*.cs|Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
            DefaultExt = isXml ? "xml" : "cs",
            AddExtension = true
        };

        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        try {
            File.WriteAllText(sfd.FileName, textEditor.Text);
            SavedAsFilePath = sfd.FileName;
            MainForm.LogSink?.Invoke($"Saved file as: {sfd.FileName}", "INFO", nameof(BtnSaveAs_Click));
        } catch (Exception ex) {
            ErrorHelper.HandleException(ex, "Failed to save file");
        }
    }

    private void BtnSave_Click(object? sender, EventArgs e) {
        if (targetInstance != null && parentControl != null) {
            // Save back to functoid instance if called from canvas
            targetInstance.CustomScriptBody = textEditor.Text;
            parentControl.OnFunctoidScriptModified(targetInstance);
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}

