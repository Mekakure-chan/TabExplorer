using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Pane
    {
        sealed class GroupButton : Button { internal int Ideal; }
        readonly Dictionary<string,GroupButton> groupButtons = new Dictionary<string,GroupButton>();
        readonly Dictionary<string,List<FolderTab>> groups = new Dictionary<string,List<FolderTab>>();
        bool HiddenByGroup(FolderTab tab)
        {
            return tab != Tab && tab.GroupFolded && !String.IsNullOrEmpty(tab.GroupName);
        }
        void ResetGroups()
        {
            groups.Clear();
            foreach (var tab in State.Tabs)
            {
                if (String.IsNullOrEmpty(tab.GroupName)) continue;
                List<FolderTab> members;
                if (!groups.TryGetValue(tab.GroupName,out members))
                    groups.Add(tab.GroupName,members=new List<FolderTab>());
                else tab.GroupFolded=members[0].GroupFolded;
                members.Add(tab);
            }
            foreach (var key in groupButtons.Keys.Where(k=>!groups.ContainsKey(k)).ToArray())
            {
                paths.SetToolTip(groupButtons[key],null);
                groupButtons[key].Dispose();
                groupButtons.Remove(key);
            }
        }
        static readonly int[] groupColors={0x036C75,0x8050A2,0xB05507,0x3962A4,0x9E4372,0x38774A};
        internal static Color GroupInk(string name)
        {
            int code=0;
            foreach(char c in name) code=(code*31+c)%997;
            return SystemInformation.HighContrast ? SystemColors.WindowText :
                Color.FromArgb(255,Color.FromArgb(groupColors[code%groupColors.Length]));
        }
        void PlaceGroup(FolderTab tab,ref int pos)
        {
            string name=tab.GroupName;
            if(String.IsNullOrEmpty(name) || groups[name][0]!=tab) return;
            GroupButton b;
            if(!groupButtons.TryGetValue(name,out b))
            {
                b=new GroupButton { FlatStyle=FlatStyle.Flat, TabStop=false, UseMnemonic=false,
                    Cursor=Cursors.Hand, AutoEllipsis=true, AccessibleName="グループ "+name };
                b.FlatAppearance.BorderSize=0;
                b.Click+=(s,e)=>{
                    if(ModifierKeys==Keys.Shift && groups.Count>1)SetGroupVisibility(false,name);
                    else ToggleGroup(name);
                };
                Point start=Point.Empty;
                bool armed=false;
                b.MouseDown+=(s,e)=>{start=e.Location;armed=e.Button==MouseButtons.Left;};
                b.MouseCaptureChanged+=(s,e)=>{if(!b.Capture)armed=false;};
                b.MouseMove+=(s,e)=>{
                    if(!armed || !b.Capture || e.Button!=MouseButtons.Left ||
                       (Math.Abs(e.X-start.X)<=SystemInformation.DragSize.Width &&
                        Math.Abs(e.Y-start.Y)<=SystemInformation.DragSize.Height))return;
                    armed=false;
                    b.Capture=false;
                    if(groups.ContainsKey(name))host.StartTabMove(this,b,groups[name][0],groups[name].Count);
                };
                b.MouseUp+=(s,e)=>{
                    if(e.Button!=MouseButtons.Right || !groups.ContainsKey(name))return;
                    host.ActivatePane(this);
                    var m=host.CreatePopupMenu();
                    m.Font=Font;
                    m.ShowImageMargin=false;
                    m.ShowCheckMargin=true;
                    m.Items.Add("グループを編集…",null,(a,z)=>EditGroup(name,null));
                    if(groups.Count>1)
                    {
                        var batch=new ToolStripMenuItem("この枠のグループ表示");
                        batch.DropDownItems.Add(new ToolStripMenuItem("このグループだけ展開",null,
                            (a,z)=>SetGroupVisibility(false,name)){ShortcutKeyDisplayString="Shift+クリック"});
                        batch.DropDownItems.Add("すべて折りたたむ",null,(a,z)=>SetGroupVisibility(false));
                        batch.DropDownItems.Add("すべて展開",null,(a,z)=>SetGroupVisibility(true));
                        m.Items.Add(batch);
                    }
                    m.Items.Add("グループを解除",null,(a,z)=>Ungroup(name));
                    m.Items.Add(new ToolStripSeparator());
                    var locations=DistinctPlaces(groups[name],false);
                    int limit=Math.Min(LogicalToDeviceUnits(540),Math.Max(120,Screen.FromControl(b).WorkingArea.Width-LogicalToDeviceUnits(160)));
                    foreach(var member in groups[name])
                    {
                        var t=member;
                        string place;
                        locations.TryGetValue(t,out place);
                        var item=new ToolStripMenuItem(MenuCaption(t,place,Font,limit).Replace("&","&&")){
                            Checked=t==Tab, ToolTipText=t.Path+(String.IsNullOrEmpty(t.Filter)?"":"\n絞り込み　"+t.Filter),
                            ShortcutKeyDisplayString=t.Pinned?"ピン留め":"",
                            BackColor=TabPalette.Fill(t.TabColor,ExplorerColors.Surface), ForeColor=ExplorerColors.Ink
                        };
                        item.Click+=(a,z)=>{if(State.Tabs.Contains(t))SelectTab(t);};
                        m.Items.Add(item);
                    }
                    m.Show(b,e.Location);
                };
                groupButtons.Add(name,b);
                strip.Controls.Add(b);
            }
            b.Text=(tab.GroupFolded?"▶ ":"▼ ")+ShortLabel(name,10)+"  "+groups[name].Count;
            b.Font=host.Emphasis;
            b.ForeColor=GroupInk(name);
            b.BackColor=ExplorerColors.Surface;
            b.Margin=addTab.Margin;
            b.Height=addTab.Height;
            b.Ideal=TextRenderer.MeasureText(b.Text,b.Font).Width+LogicalToDeviceUnits(14);
            paths.SetToolTip(b,name+"　"+groups[name].Count+" タブ\nクリックで開閉、ドラッグで別枠にまとめて移動、右クリックで編集・タブ選択"+
                (groups.Count>1?"\nShift+クリックでこのグループだけ展開":""));
            if(strip.Controls.GetChildIndex(b)!=pos)strip.Controls.SetChildIndex(b,pos);
            pos++;
        }
        internal void SetGroupVisibility(bool expandAll,string only=null)
        {
            if(only!=null && !groups.ContainsKey(only))return;
            foreach(var pair in groups)
                foreach(var t in pair.Value)t.GroupFolded=!expandAll && pair.Key!=only;
            RenderTabs();
            host.Dirty();
            FocusFiles();
        }
        void ToggleGroup(string name)
        {
            List<FolderTab> members;
            if(!groups.TryGetValue(name,out members))return;
            bool fold=!members[0].GroupFolded;
            foreach(var t in members)t.GroupFolded=fold;
            RenderTabs();host.Dirty();FocusFiles();
        }
        void Ungroup(string name)
        {
            foreach(var t in State.Tabs.Where(t=>t.GroupName==name)){t.GroupName="";t.GroupFolded=false;}
            RenderTabs();host.Dirty();
        }
        ToolStripMenuItem GroupMenu(FolderTab t)
        {
            var menu=new ToolStripMenuItem("タブのグループ");
            menu.DropDownItems.Add("新しいグループ…",null,(s,e)=>EditGroup("",t));
            if(!String.IsNullOrEmpty(t.GroupName))
            {
                menu.DropDownItems.Add("グループを編集…",null,(s,e)=>EditGroup(t.GroupName,null));
                menu.DropDownItems.Add("このタブを外す",null,(s,e)=>{t.GroupName="";t.GroupFolded=false;RenderTabs();host.Dirty();});
            }
            if(groups.Count>0)menu.DropDownItems.Add(new ToolStripSeparator());
            foreach(var key in groups.Keys)
            {
                string name=key;
                var item=new ToolStripMenuItem(ShortLabel(name,24).Replace("&","&&")) { Checked=t.GroupName==key,ToolTipText=name };
                item.Click+=(s,e)=>{
                    if(!State.Tabs.Contains(t) || t.GroupName==name || !groups.ContainsKey(name))return;
                    t.GroupFolded=groups[name][0].GroupFolded;
                    t.GroupName=name;
                    RenderTabs();host.Dirty();
                };
                menu.DropDownItems.Add(item);
            }
            return menu;
        }
        void EditGroup(string original, FolderTab seed)
        {
            var tabs=State.Tabs.ToArray();
            using(var d=new Form { Text=seed==null?"グループを編集":"新しいグループ", Font=host.Font,
                AutoScaleMode=AutoScaleMode.Dpi, StartPosition=FormStartPosition.CenterParent,
                ClientSize=new Size(458,410),MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,FormBorderStyle=FormBorderStyle.FixedDialog })
            {
                const int nameLimit = 32;
                var input=new WordTextBox{Left=16,Top=36,Width=426,Text=original,MaxLength=2048,AccessibleName="グループ名"};
                var list=new CheckedListBox{Left=16,Top=98,Width=426,Height=250,HorizontalScrollbar=true,CheckOnClick=true,AccessibleName="まとめるタブ"};
                foreach(var t in tabs)
                    list.Items.Add((String.IsNullOrEmpty(t.GroupName)?"":"【"+ShortLabel(t.GroupName,10)+"】 ")+t.Title+"　"+t.Path,
                        seed==null?t.GroupName==original:t==seed);
                var ok=new Button{Left=248,Top=360,Width=90,Height=32,Text="保存",DialogResult=DialogResult.OK};
                var cancel=new Button{Left=346,Top=360,Width=96,Height=32,Text="キャンセル",DialogResult=DialogResult.Cancel};
                var hint=new Label{Left=16,Top=69,Width=426,Height=26};
                d.Controls.AddRange(new Control[]{input,list,ok,cancel,hint,new Label{Left=16,Top=10,Text="グループ名",AutoSize=true}});
                d.AcceptButton=ok;d.CancelButton=cancel;
                Action<int> validate=count=>{
                    string key=TabPalette.CleanAlias(input.Text);
                    bool conflict=key!=original && groups.ContainsKey(key);
                    bool tooLong = input.TextLength > nameLimit && input.Text != original;
                    hint.ForeColor = tooLong || conflict ? ExplorerColors.ErrorInk : ExplorerColors.Ink;
                    hint.Text = tooLong ? "グループ名を " + nameLimit + " 文字以内にしてください。　" + input.TextLength + " / " + nameLimit :
                        conflict ? "この枠に同名のグループがあります" :
                        "まとめるタブ　"+count+" 件選択　（他のグループからは移動）";
                    ok.Enabled=!tooLong && !conflict && key.Length>0 && count>0;
                };
                input.TextChanged+=(s,e)=>validate(list.CheckedItems.Count);
                list.ItemCheck+=(s,e)=>validate(list.CheckedItems.Count+(e.NewValue==CheckState.Checked?1:-1));
                validate(list.CheckedItems.Count);
                int first=list.CheckedIndices.Count>0?list.CheckedIndices[0]:0;
                list.SelectedIndex=first;
                list.TopIndex=Math.Max(0,first-3);
                if(d.ShowDialog(host)!=DialogResult.OK || !ok.Enabled)return;
                bool folded=seed==null && groups.ContainsKey(original) && groups[original][0].GroupFolded;
                string updated=TabPalette.CleanAlias(input.Text);
                for(int i=0;i<tabs.Length;i++)
                {
                    var t=tabs[i];
                    if(list.GetItemChecked(i)){t.GroupName=updated;t.GroupFolded=folded;}
                    else if(t.GroupName==original){t.GroupName="";t.GroupFolded=false;}
                }
                RenderTabs();host.Dirty();
            }
        }
    }
}
