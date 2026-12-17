using System;
using System.IO;
using System.Drawing;
using System.Threading.Tasks;

namespace TabExplorer
{
    static partial class Check
    {
        static async Task CheckFileIcons(MainWindow window)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "file-icons")).FullName;
            foreach (string name in new[] {"01.txt", "02.TXT", "03.zip", "04.jpg", "05.unknownqa", "06"})
                File.WriteAllText(Path.Combine(dir, name), "placeholder");
            File.Copy(app, Path.Combine(dir, "07.exe"));
            File.Copy(Path.Combine(Environment.SystemDirectory, "notepad.exe"), Path.Combine(dir, "08.exe"));
            File.WriteAllBytes(Path.Combine(dir, "09.png"), SolidPng(Color.Green));
            var pane = window.Panes[2];
            var original = pane.Tab;
            pane.AddTab(dir, false);
            var added = pane.Tab;
            try
            {
                pane.SetView(false);
                await Until(() => pane.List.VirtualListSize == 9, 5000, "icon test folder");
                Func<int,int> slot = i => pane.List.Items[i].ImageIndex;
                await Until(() => slot(0) > 2 && slot(1) > 2 && slot(2) > 2 && slot(6) > 2 && slot(7) > 2,
                    7000, "Shell detail icons");
                Assert(slot(0) == slot(1) && slot(0) != slot(2), "case variants reuse one type icon, ZIP remains separate");
                Assert(slot(6) != slot(7), "EXEs use per-file icon slots");
                pane.SetView(true);
                pane.SetThumbnailSize(0);
                await Until(() => slot(0) >= 2 && slot(1) >= 2 && slot(2) >= 2, 6000, "tile icons");
                Assert(slot(0) == slot(1) && slot(0) != slot(2), "type icons in thumbnail view");
                pane.List.EnsureVisible(3);
                await Until(() => slot(3) >= 2, 6000, "broken JPEG falls back to a file type icon");
                Assert(slot(3) != slot(0), "damaged image does not use the text icon");
                pane.List.EnsureVisible(8);
                await Until(() => InspectTileColor(pane, "09.png", Color.Green), 6000, "mixed list keeps actual image");
                Assert(InspectTileColor(pane, "09.png", Color.Green), "valid image takes precedence over its type icon");
                pane.Filter("*.txt");
                pane.SetView(false);
                pane.SetView(true);
                pane.SetThumbnailSize(1);
                await Until(() => pane.List.VirtualListSize == 2 && slot(0) >= 2 && slot(0) == slot(1), 5000, "filtered icon resize");
                int count = pane.List.LargeImageList.Images.Count;
                for (int i = 0; i < 3; i++)
                {
                    pane.RefreshFolder();
                    await Until(() => pane.List.VirtualListSize == 2 && slot(0) >= 2 && slot(0) == slot(1), 5000, "refresh type icon");
                }
                Assert(pane.List.LargeImageList.Images.Count == count, "refresh recycles icon slots after filtering and resizing");
            }
            finally
            {
                pane.SelectTab(original);
                pane.CloseTab(added);
            }
        }
    }
}