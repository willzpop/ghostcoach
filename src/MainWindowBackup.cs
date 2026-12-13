// Assetto Corsa tab: back up mods, CSP and Content Manager to Google Drive (through Google Drive for desktop's folder),
// and go back to any earlier backup.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GhostCoach
{
    public partial class MainWindow
    {
        StackPanel _bkList;
        TextBlock _bkStatus;
        bool _bkBusy;
        AcBackup _bkRunning;

        AcBackup NewBackup()
        {
            return new AcBackup
            {
                AcDir = ActiveReset.AcDir(), CmExeDir = _cfg.AcCmDir, Dest = _cfg.AcBackupDir, PlainCopy = _cfg.AcBackupPlain,
                Log = s => _ctl.Log(s),
                Progress = s => Dispatcher.BeginInvoke(new Action(() => { if (_bkStatus != null) _bkStatus.Text = s; }))
            };
        }

        UIElement BuildModBackupCard()
        {
            var cfg = _cfg;
            var c = Card("Back up mods, CSP and Content Manager",
                "Saves your mod cars and tracks, Custom Shaders Patch, apps, weather, filters, AC settings and Content Manager. Kunos' own cars and tracks are left out (Steam restores them). " +
                "Each file is stored once, so later backups only add what changed. Every backup stays available to go back to.");

            // destination
            string gd = AcBackup.GoogleDrive();
            if (string.IsNullOrEmpty(cfg.AcBackupDir) && gd != null) { cfg.AcBackupDir = gd; cfg.Save(); }
            var dest = new TextBox { Text = cfg.AcBackupDir, Width = 460, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            dest.LostFocus += (s, e) => { cfg.AcBackupDir = dest.Text.Trim(); cfg.Save(); RefreshBackups(); };
            var dr = Row();
            dr.Children.Add(new TextBlock { Text = "Backup folder", Width = 130, VerticalAlignment = VerticalAlignment.Center });
            dr.Children.Add(dest);
            dr.Children.Add(Btn("Use Google Drive", () =>
            {
                string g = AcBackup.GoogleDrive();
                if (g == null) { _bkStatus.Text = "Google Drive for desktop isn't installed or signed in. Install it (button on the right), sign in, then press this again."; return; }
                dest.Text = g; cfg.AcBackupDir = g; cfg.Save(); RefreshBackups();
            }));
            dr.Children.Add(Btn("Get Google Drive for desktop", () => Open("https://www.google.com/drive/download/")));
            Body(c).Children.Add(dr);
            Body(c).Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(130, 0, 0, 8),
                Text = gd != null ? "Google Drive for desktop found: backups in \"My Drive\" are uploaded to your Google Drive automatically."
                                  : "Google Drive for desktop wasn't found. With it installed, backups put in its \"My Drive\" folder upload to Google Drive by themselves. Any other folder or drive works too." });

            // Content Manager location
            if (string.IsNullOrEmpty(cfg.AcCmDir)) { var f = AcBackup.FindCm(ActiveReset.AcDir()); if (f != null) { cfg.AcCmDir = f; cfg.Save(); } }
            var cm = new TextBox { Text = cfg.AcCmDir, Width = 460, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            cm.LostFocus += (s, e) => { cfg.AcCmDir = cm.Text.Trim(); cfg.Save(); };
            var cr = Row();
            cr.Children.Add(new TextBlock { Text = "Content Manager", Width = 130, VerticalAlignment = VerticalAlignment.Center });
            cr.Children.Add(cm);
            cr.Children.Add(new TextBlock { Text = "folder with Content Manager.exe (its settings are always included)", Foreground = DimB, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            Body(c).Children.Add(cr);

            // backup now
            var label = new TextBox { Width = 300, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var br = Row();
            br.Children.Add(new TextBlock { Text = "Note (optional)", Width = 130, VerticalAlignment = VerticalAlignment.Center });
            br.Children.Add(label);
            br.Children.Add(Btn("Back up now", () => RunBackup(label.Text.Trim()), true));
            br.Children.Add(Btn("Stop", () => { if (_bkRunning != null) _bkRunning.Cancel = true; }));
            Body(c).Children.Add(br);
            Body(c).Children.Add(Toggle("Back up the current state before restoring", "So a restore can always be undone", cfg.AcBackupBeforeRestore, v => { cfg.AcBackupBeforeRestore = v; cfg.Save(); }));
            Body(c).Children.Add(Toggle("Plain copy you can browse",
                "Also keeps the newest backup as ordinary files in \"" + AcBackup.PlainFolder + "\", to open or copy by hand. Takes about as much space again as your mods.",
                cfg.AcBackupPlain, v => { cfg.AcBackupPlain = v; cfg.Save(); }));
            var pr = Row();
            pr.Margin = new Thickness(0, 0, 0, 4);
            pr.Children.Add(Btn("Make plain copy now", RunPlainCopy));
            pr.Children.Add(Btn("Open plain copy", () =>
            {
                var p = NewBackup().PlainPath;
                if (p == null || !Directory.Exists(p)) { _bkStatus.Text = "No plain copy yet: press Make plain copy now, or Back up now."; return; }
                Open(p);
            }));
            Body(c).Children.Add(pr);
            _bkStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left,
                Text = "Close Assetto Corsa and Content Manager before backing up or restoring. The first backup copies all your mods and can take a while." };
            Body(c).Children.Add(_bkStatus);
            Body(c).Children.Add(new TextBlock { Text = "Backups", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) });
            _bkList = new StackPanel();
            Body(c).Children.Add(_bkList);
            RefreshBackups();
            return c;
        }

        void RefreshBackups()
        {
            if (_bkList == null) return;
            _bkList.Children.Clear();
            if (string.IsNullOrEmpty(_cfg.AcBackupDir)) { _bkList.Children.Add(new TextBlock { Text = "Choose a backup folder first.", Foreground = DimB }); return; }
            List<BackupSnapshot> snaps;
            try { snaps = NewBackup().List(); }
            catch (Exception ex) { _bkList.Children.Add(new TextBlock { Text = "Couldn't read the backup folder: " + ex.Message, Foreground = WarnB }); return; }
            if (snaps.Count == 0) { _bkList.Children.Add(new TextBlock { Text = "No backups yet.", Foreground = DimB }); return; }
            foreach (var s in snaps)
            {
                var snap = s;
                var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var when = new TextBlock { Text = s.When, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                var what = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = BodyTextB,
                    Text = (s.Label.Length > 0 ? s.Label + "   " : "") + string.Format(CultureInfo.InvariantCulture, "{0:N0} files, {1:N1} GB. ", s.FileCount, s.TotalBytes / 1073741824.0) + string.Join(", ", s.Summary) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                btns.Children.Add(Btn("Restore", () => RunRestore(snap)));
                btns.Children.Add(Btn("Delete", () => DeleteBackup(snap)));
                Grid.SetColumn(what, 1); Grid.SetColumn(btns, 2);
                g.Children.Add(when); g.Children.Add(what); g.Children.Add(btns);
                _bkList.Children.Add(g);
            }
        }

        static bool AcRunning()
        {
            foreach (var n in new[] { "acs", "acs_x86", "Content Manager", "Content Manager Safe" })
            {
                var p = Process.GetProcessesByName(n);
                bool any = p.Length > 0;
                foreach (var x in p) x.Dispose();
                if (any) return true;
            }
            return false;
        }

        async void RunBackup(string label)
        {
            if (_bkBusy) return;
            if (string.IsNullOrEmpty(_cfg.AcBackupDir)) { _bkStatus.Text = "Choose a backup folder first."; return; }
            if (AcRunning()) { _bkStatus.Text = "Close Assetto Corsa and Content Manager first: files they have open can't be copied."; _bkStatus.Foreground = WarnB; return; }
            _bkStatus.Foreground = BodyTextB;
            _bkBusy = true;
            var b = NewBackup(); _bkRunning = b;
            try { await Task.Run(() => b.Backup(label)); }
            catch (OperationCanceledException) { _bkStatus.Text = "Backup stopped. Nothing was lost: files already stored are reused next time."; }
            catch (Exception ex) { _bkStatus.Text = "Backup failed: " + ex.Message; _bkStatus.Foreground = WarnB; _ctl.Log("Backup failed: " + ex); }
            finally { _bkBusy = false; _bkRunning = null; RefreshBackups(); }
        }

        async void RunPlainCopy()
        {
            if (_bkBusy) return;
            if (string.IsNullOrEmpty(_cfg.AcBackupDir)) { _bkStatus.Text = "Choose a backup folder first."; return; }
            _bkStatus.Foreground = BodyTextB;
            _bkBusy = true;
            var b = NewBackup(); _bkRunning = b;
            try { await Task.Run(() => b.MakePlainCopy()); }
            catch (OperationCanceledException) { _bkStatus.Text = "Plain copy stopped part-way. Press Make plain copy now again to finish it."; }
            catch (Exception ex) { _bkStatus.Text = "Plain copy failed: " + ex.Message; _bkStatus.Foreground = WarnB; _ctl.Log("Plain copy failed: " + ex); }
            finally { _bkBusy = false; _bkRunning = null; }
        }

        async void RunRestore(BackupSnapshot s)
        {
            if (_bkBusy) return;
            if (AcRunning()) { _bkStatus.Text = "Close Assetto Corsa and Content Manager first."; _bkStatus.Foreground = WarnB; return; }
            string leftovers = Path.Combine(Controller.DataRoot, "ac restore leftovers", DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
            if (MessageBox.Show(this,
                "Put your mods, CSP, apps, AC settings and Content Manager back as they were on " + s.When + "?\n\n" +
                "Files that changed since are overwritten with the backed-up versions. Files added since (for example mods installed later) are moved to:\n" + leftovers + "\n\nNothing is deleted." +
                (_cfg.AcBackupBeforeRestore ? "\n\nYour current state is backed up first." : ""),
                "Restore backup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _bkStatus.Foreground = BodyTextB;
            _bkBusy = true;
            var b = NewBackup(); _bkRunning = b;
            bool first = _cfg.AcBackupBeforeRestore;
            try
            {
                await Task.Run(() =>
                {
                    if (first) b.Backup("Before restoring " + s.When);
                    b.Restore(s.Id, leftovers);
                });
            }
            catch (OperationCanceledException) { _bkStatus.Text = "Restore stopped part-way. Run it again to finish, or restore the 'Before restoring' backup."; _bkStatus.Foreground = WarnB; }
            catch (Exception ex) { _bkStatus.Text = "Restore failed: " + ex.Message; _bkStatus.Foreground = WarnB; _ctl.Log("Restore failed: " + ex); }
            finally { _bkBusy = false; _bkRunning = null; RefreshBackups(); }
        }

        async void DeleteBackup(BackupSnapshot s)
        {
            if (_bkBusy) return;
            if (MessageBox.Show(this, "Delete the backup of " + s.When + (s.Label.Length > 0 ? " (" + s.Label + ")" : "") + "?\n\nThis can't be undone. Files that other backups still use are kept.",
                "Delete backup", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _bkBusy = true;
            var b = NewBackup();
            try { double mb = await Task.Run(() => b.Delete(s.Id)); _bkStatus.Text = string.Format(CultureInfo.InvariantCulture, "Backup deleted, {0:N0} MB freed.", mb); }
            catch (Exception ex) { _bkStatus.Text = "Delete failed: " + ex.Message; }
            finally { _bkBusy = false; RefreshBackups(); }
        }
    }
}
