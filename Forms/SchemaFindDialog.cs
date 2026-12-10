using SkiaMapper.Models;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SkiaMapper.Forms;

public class SchemaFindDialog : Form {
    private readonly TextBox _searchBox;
    private readonly Label _statusLabel;
    private readonly Func<string, bool, (int index, int count)> _onFindNext;
    private readonly Action _onClear;
    private string _lastSubmittedQuery = string.Empty;

    public SchemaFindDialog(
        string title,
        string initialQuery,
        Func<string, bool, (int index, int count)> onFindNext,
        Action onClear) {
        _onFindNext = onFindNext ?? throw new ArgumentNullException(nameof(onFindNext));
        _onClear = onClear ?? throw new ArgumentNullException(nameof(onClear));

        Text = title;
        Width = 360;
        Height = 135;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        KeyPreview = true;

        _searchBox = new TextBox {
            Left = 12,
            Top = 12,
            Width = 320,
            Text = initialQuery ?? string.Empty
        };

        var findNextBtn = new Button {
            Text = "Find Next",
            Left = 12,
            Top = 44,
            Width = 86
        };
        findNextBtn.Click += (s, e) => TriggerFindNext();

        var clearBtn = new Button {
            Text = "Clear",
            Left = 104,
            Top = 44,
            Width = 70
        };
        clearBtn.Click += (s, e) => {
            _searchBox.Text = string.Empty;
            _lastSubmittedQuery = string.Empty;
            _statusLabel.Text = string.Empty;
            _onClear();
            _searchBox.Focus();
        };

        _statusLabel = new Label {
            Left = 182,
            Top = 49,
            Width = 152,
            AutoEllipsis = true,
            ForeColor = Color.DimGray
        };

        Controls.AddRange(new Control[] { _searchBox, findNextBtn, clearBtn, _statusLabel });
        AcceptButton = findNextBtn;
    }

    public void FocusInput() {
        _searchBox.Focus();
        _searchBox.SelectAll();
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) {
            Hide();
            e.Handled = true;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        if (e.CloseReason == CloseReason.UserClosing) {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    private void TriggerFindNext() {
        string query = (_searchBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(query)) {
            _lastSubmittedQuery = string.Empty;
            _statusLabel.Text = string.Empty;
            _onClear();
            return;
        }

        bool resetIndex = !string.Equals(query, _lastSubmittedQuery, StringComparison.OrdinalIgnoreCase);
        _lastSubmittedQuery = query;
        var (index, count) = _onFindNext(query, resetIndex);
        _statusLabel.Text = count > 0 ? $"Match {index + 1} of {count}" : "No matches";
    }

    public static void DrawFindIcon(SKCanvas canvas, SKRect rect, SKPaint strokePaint) {
        float cx = rect.MidX - 1.5f;
        float cy = rect.MidY - 1.5f;
        canvas.DrawCircle(cx, cy, 4.2f, strokePaint);
        canvas.DrawLine(cx + 3f, cy + 3f, cx + 6.5f, cy + 6.5f, strokePaint);
    }

    public static List<string> FindMatchingTreePaths(
        SchemaNode? root,
        string query,
        Func<string, string?>? extraTextSelector = null) {
        var matches = new List<string>();
        if (root == null || string.IsNullOrWhiteSpace(query)) return matches;
        CollectTreeMatches(root, query.Trim(), string.Empty, extraTextSelector, matches);
        return matches;
    }

    private static bool CollectTreeMatches(
        SchemaNode node,
        string query,
        string parentPath,
        Func<string, string?>? extraTextSelector,
        List<string> matches) {
        string currentPath = string.IsNullOrEmpty(parentPath) ? node.Name : $"{parentPath}/{node.Name}";
        bool selfMatches = node.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (!selfMatches && extraTextSelector != null) {
            string? extra = extraTextSelector(currentPath);
            if (!string.IsNullOrEmpty(extra) && extra.Contains(query, StringComparison.OrdinalIgnoreCase)) {
                selfMatches = true;
            }
        }

        if (selfMatches) {
            matches.Add(currentPath);
        }

        bool childMatched = false;
        if (node.Children != null) {
            foreach (var child in node.Children) {
                if (CollectTreeMatches(child, query, currentPath, extraTextSelector, matches)) {
                    childMatched = true;
                }
            }
        }

        if (childMatched) {
            node.IsExpanded = true;
        }

        return selfMatches || childMatched;
    }

    public static float ComputeScrollToNodeY(float nodeContentY, float viewableHeight, float maxContentHeight) {
        if (maxContentHeight <= viewableHeight || viewableHeight <= 0f) return 0f;
        float desiredScrollY = -(nodeContentY - (viewableHeight * 0.4f));
        float minScrollY = -(maxContentHeight - viewableHeight);
        return Math.Clamp(desiredScrollY, minScrollY, 0f);
    }
}

