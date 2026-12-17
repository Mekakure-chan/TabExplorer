using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Pane
    {
        readonly Dictionary<string, int> detailIcons = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> detailOrder = new Queue<string>();
        readonly Stack<int> spareIcons = new Stack<int>();
        readonly HashSet<string> iconMisses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<int> iconRows = new Queue<int>();
        readonly HashSet<int> requestedIcons = new HashSet<int>();
        bool loadingIcons;
        int iconGeneration;

        void ResetIconRequests()
        {
            iconGeneration++;
            iconRows.Clear();
            requestedIcons.Clear();
        }

        void ClearDetailIcons(bool replaced)
        {
            if (replaced) spareIcons.Clear();
            else foreach (int slot in detailIcons.Values) spareIcons.Push(slot);
            detailOrder.Clear();
            detailIcons.Clear();
            iconMisses.Clear();
            ResetIconRequests();
        }

        // Virtual item retrieval also runs for keyboard search and selection.
        // Defer the visibility check until the native list has finished layout.
        int FileSlot(Entry r, int row, int fallback)
        {
            int slot;
            var icons = Tab.Pictures ? slots : detailIcons;
            if (icons.TryGetValue(r.IconKey, out slot)) return slot;
            if (!live || !List.IsHandleCreated || iconMisses.Contains(r.IconKey)) return fallback;
            if (requestedIcons.Add(row)) iconRows.Enqueue(row);
            ScheduleIcons();
            return fallback;
        }

        void ScheduleIcons()
        {
            if (loadingIcons || !IsHandleCreated || IsDisposed || Disposing) return;
            loadingIcons = true;
            BeginInvoke((Action)LoadIcons);
        }

        async void LoadIcons()
        {
            try
            {
                int budget = 64;
                while (budget-- > 0 && iconRows.Count != 0 && live && !IsDisposed && List.IsHandleCreated)
                {
                    int i = iconRows.Dequeue();
                    bool tile = Tab.Pictures;
                    var icons = tile ? slots : detailIcons;
                    // GetItemRect may synchronously request the same item.
                    bool visible = i < rows.Length && !icons.ContainsKey(rows[i].IconKey) &&
                        !iconMisses.Contains(rows[i].IconKey) &&
                        List.ClientRectangle.IntersectsWith(List.GetItemRect(i));
                    requestedIcons.Remove(i);
                    if (!visible) continue;
                    var r = rows[i];
                    int generation = iconGeneration;
                    Size size = (tile ? large : small).ImageSize;
                    using (var bitmap = await ShellIcons.Load(r, size, tile))
                    {
                        if (IsDisposed || !live || !List.IsHandleCreated) return;
                        if (generation != iconGeneration || tile != Tab.Pictures) continue;
                        if (bitmap == null)
                        {
                            if (iconMisses.Count >= 512) iconMisses.Clear();
                            iconMisses.Add(r.IconKey);
                            continue;
                        }
                        if (tile) StoreTile(r.IconKey, bitmap, size);
                        else StoreDetailIcon(r.IconKey, bitmap);
                        if (r.OwnIcon) List.RedrawItems(i, i, false);
                        else List.Invalidate(); // All visible files of this type share the slot.
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) SetStatus("アイコンを取得できませんでした。 " + ex.Message);
            }
            finally
            {
                loadingIcons = false;
                if (live && iconRows.Count != 0 && List.IsHandleCreated) ScheduleIcons();
            }
        }

        void StoreDetailIcon(string key, Bitmap bitmap)
        {
            int slot;
            if (spareIcons.Count > 0) slot = spareIcons.Pop();
            else if (detailOrder.Count >= Math.Max(192, List.ClientSize.Height / bitmap.Height + 2))
            {
                string old = detailOrder.Dequeue();
                slot = detailIcons[old];
                detailIcons.Remove(old);
            }
            else slot = small.Images.Count;
            if (slot == small.Images.Count) small.Images.Add(bitmap);
            else small.Images[slot] = bitmap;
            detailIcons[key] = slot;
            detailOrder.Enqueue(key);
        }
    }
}