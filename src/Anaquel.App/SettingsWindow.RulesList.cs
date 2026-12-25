using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    /// <summary>Configuración › Reglas: the list of automatic rules and the form of the selected one.</summary>
    internal sealed partial class SettingsWindow
    {
        List<AutoRule> _rules = new List<AutoRule>();
        bool _loadingRule;

        AutoRule CurrentRule => RulesList.SelectedItem as AutoRule;

        static AutoRule CloneRule(AutoRule r) => new AutoRule
        {
            Name = r.Name, Enabled = r.Enabled, AutoRun = r.AutoRun, Extensions = r.Extensions, NameContains = r.NameContains, NameRegex = r.NameRegex,
            ContentContains = r.ContentContains, MinSizeKb = r.MinSizeKb, MaxSizeKb = r.MaxSizeKb, OlderThanDays = r.OlderThanDays,
            Action = r.Action, Destination = r.Destination, RenamePattern = r.RenamePattern, StopAfter = r.StopAfter,
        };

        void InitRuleList()
        {
            _rules = _config.Rules.Items.Select(CloneRule).ToList();
            RulesList.ItemsSource = _rules;
            RulesList.SelectionChanged += (_, __) => LoadRuleForm();
            RuleAddButton.Click += (_, __) =>
            {
                var rule = new AutoRule { Name = "Regla " + (_rules.Count + 1) };
                _rules.Add(rule);
                RulesList.Items.Refresh();
                RulesList.SelectedItem = rule;
            };
            RuleRemoveButton.Click += (_, __) =>
            {
                var rule = CurrentRule;
                if (rule == null) return;
                _rules.Remove(rule);
                RulesList.Items.Refresh();
                LoadRuleForm();
            };
            RuleUpButton.Click += (_, __) => MoveRule(-1);
            RuleDownButton.Click += (_, __) => MoveRule(1);
            RuleDestChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta de destino de la regla" };
                if (dialog.ShowDialog() == Forms.DialogResult.OK) RuleDestBox.Text = dialog.SelectedPath.TrimEnd((char)92, (char)47);
            };

            foreach (var box in new[] { RuleNameBox, RuleExtBox, RuleNameContainsBox, RuleRegexBox, RuleContentBox, RuleMinBox, RuleMaxBox, RuleAgeBox, RuleDestBox, RuleRenameBox })
                box.TextChanged += (_, __) => ReadRuleForm();
            foreach (var box in new[] { RuleAutoBox, RuleStopBox }) { box.Checked += (_, __) => ReadRuleForm(); box.Unchecked += (_, __) => ReadRuleForm(); }
            RuleActionBox.SelectionChanged += (_, __) => ReadRuleForm();
            LoadRuleForm();
        }

        void MoveRule(int delta)
        {
            var rule = CurrentRule;
            if (rule == null) return;
            var index = _rules.IndexOf(rule);
            var target = index + delta;
            if (target < 0 || target >= _rules.Count) return;
            _rules.RemoveAt(index);
            _rules.Insert(target, rule);
            RulesList.Items.Refresh();
            RulesList.SelectedItem = rule;
        }

        void LoadRuleForm()
        {
            var rule = CurrentRule;
            RuleForm.IsEnabled = rule != null;
            _loadingRule = true;
            try
            {
                var r = rule ?? new AutoRule { Name = "" };
                RuleNameBox.Text = r.Name;
                RuleAutoBox.IsChecked = r.AutoRun;
                RuleExtBox.Text = r.Extensions;
                RuleNameContainsBox.Text = r.NameContains;
                RuleRegexBox.Text = r.NameRegex;
                RuleContentBox.Text = r.ContentContains;
                RuleMinBox.Text = r.MinSizeKb > 0 ? r.MinSizeKb.ToString() : "";
                RuleMaxBox.Text = r.MaxSizeKb > 0 ? r.MaxSizeKb.ToString() : "";
                RuleAgeBox.Text = r.OlderThanDays > 0 ? r.OlderThanDays.ToString() : "";
                RuleActionBox.SelectedIndex = Math.Max(0, Array.IndexOf(RuleEngine.Actions, r.Action));
                RuleDestBox.Text = r.Destination;
                RuleRenameBox.Text = r.RenamePattern;
                RuleStopBox.IsChecked = r.StopAfter;
            }
            finally { _loadingRule = false; }
            ShowRuleKind();
        }

        void ReadRuleForm()
        {
            var rule = CurrentRule;
            if (_loadingRule || rule == null) return;
            rule.Name = RuleNameBox.Text;
            rule.AutoRun = RuleAutoBox.IsChecked == true;
            rule.Extensions = RuleExtBox.Text;
            rule.NameContains = RuleNameContainsBox.Text;
            rule.NameRegex = RuleRegexBox.Text;
            rule.ContentContains = RuleContentBox.Text;
            long min, max; int age;
            long.TryParse(RuleMinBox.Text.Trim(), out min);
            long.TryParse(RuleMaxBox.Text.Trim(), out max);
            int.TryParse(RuleAgeBox.Text.Trim(), out age);
            rule.MinSizeKb = Math.Max(0, min);
            rule.MaxSizeKb = Math.Max(0, max);
            rule.OlderThanDays = Math.Max(0, age);
            rule.Action = (RuleActionBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "Move";
            rule.Destination = RuleDestBox.Text.Trim();
            rule.RenamePattern = RuleRenameBox.Text;
            rule.StopAfter = RuleStopBox.IsChecked == true;
            RulesList.Items.Refresh();
            ShowRuleKind();
        }

        /// <summary>Shows the fields that belong to the chosen action, and an example of what it would do.</summary>
        void ShowRuleKind()
        {
            var action = (RuleActionBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string;
            var rename = action == "Rename";
            var derive = RuleEngine.IsDerive(action);
            RuleDestLabel.Text = derive ? "Guardar el documento nuevo en (vacío = junto al original):" : "Carpeta de destino:";
            RuleDestPanel.Visibility = rename ? Visibility.Collapsed : Visibility.Visible;
            RuleRenamePanel.Visibility = rename ? Visibility.Visible : Visibility.Collapsed;

            var pattern = rename ? RuleRenameBox.Text : RuleDestBox.Text;
            RulePreviewLine.Text = string.IsNullOrWhiteSpace(pattern) || CurrentRule == null ? "" :
                (rename ? "«Informe.pdf» creado el 5 de marzo de 2026 se llamaría: " : derive ? "«Informe.pdf» creado el 5 de marzo de 2026 daría un documento nuevo en: " : "«Informe.pdf» creado el 5 de marzo de 2026 iría a: ") +
                ExampleExpand(pattern, rename) + (rename ? ".pdf" : "");
        }

        static string ExampleExpand(string pattern, bool rename)
        {
            var text = pattern
                .Replace("{yyyy}", "2026").Replace("{yy}", "26").Replace("{MM}", "03").Replace("{dd}", "05")
                .Replace("{name}", "Informe").Replace("{ext}", "pdf").Replace("{parent}", "Descargas");
            return rename ? text.Trim() : text;
        }
    }
}
