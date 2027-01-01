// Survivalists Mod Manager v0.2.0
// C# 5 / .NET Framework 4.x. Offline, local single-player mod manager.
// No native API calls, downloads, process injection or elevation.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;

[assembly: AssemblyTitle("Survivalists Mod Manager")]
[assembly: AssemblyDescription("Offline local game patch manager")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

public class Patch {
    public long offset { get; set; }
    public string original { get; set; }
    public string replacement { get; set; }
}
public class Mod {
    public string id { get; set; }
    public string name { get; set; }
    public string version { get; set; }
    public string description { get; set; }
    public string target { get; set; }
    public string sha256 { get; set; }
    public Patch[] patches { get; set; }
}
public class State {
    public string originalSha256 { get; set; }
    public string[] managedHashes { get; set; }
}
static class Engine {
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    public static string Hash(byte[] bytes) {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
    public static string FileHash(string path) {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }
    static bool IsHash(string text) {
        return text != null && Regex.IsMatch(text, @"\A[0-9a-fA-F]{64}\z");
    }
    static bool EqualHash(string a, string b) {
        return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    }
    static byte[] Hex(string text) {
        if (text == null || !Regex.IsMatch(text,@"\A[0-9a-fA-F]{2}(?:\s+[0-9a-fA-F]{2})*\z"))
            throw new InvalidDataException("Invalid hexadecimal bytes.");
        return Regex.Split(text,@"\s+").Select(x => Convert.ToByte(x,16)).ToArray();
    }
    static void Validate(Mod m) {
        if (m == null || m.id == null || !Regex.IsMatch(m.id,@"\A[A-Za-z0-9_-]{1,80}\z") ||
            String.IsNullOrWhiteSpace(m.name) || m.target != "GameAssembly.dll" ||
            !IsHash(m.sha256) || m.patches == null || m.patches.Length == 0)
            throw new InvalidDataException("Invalid mod manifest.");
        foreach (var p in m.patches) {
            if (p == null || p.offset < 0 || Hex(p.original).Length != Hex(p.replacement).Length)
                throw new InvalidDataException("Invalid patch offset or byte length.");
        }
    }
    public static Mod ReadMod(string path) {
        if (new FileInfo(path).Length > 1024*1024) throw new InvalidDataException("Manifest exceeds 1 MB.");
        // Require an explicit, integral offset instead of the default value zero.
        string text = File.ReadAllText(path);
        var raw = Json.DeserializeObject(text) as Dictionary<string,object>;
        if (raw == null || !raw.ContainsKey("patches")) throw new InvalidDataException("Missing patches.");
        var items = raw["patches"] as object[];
        if (items == null) throw new InvalidDataException("Invalid patches.");
        foreach (var item in items) {
            var obj = item as Dictionary<string,object>;
            if (obj == null || !obj.ContainsKey("offset") ||
                !(obj["offset"] is int || obj["offset"] is long))
                throw new InvalidDataException("Patch offset must be an integer.");
        }
        var m = Json.Deserialize<Mod>(text);
        Validate(m);
        return m;
    }
    sealed class Range {
        public long Start, End;
        public byte[] After;
        public string Name;
    }
    public static byte[] Build(byte[] original, IList<Mod> mods) {
        string sha = Hash(original);
        var ranges = new List<Range>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods) {
            Validate(mod);
            if (!ids.Add(mod.id)) throw new InvalidDataException("Duplicate mod: " + mod.name);
            if (!EqualHash(sha,mod.sha256)) throw new InvalidDataException("Unsupported game version for " + mod.name + ".");
            foreach (var p in mod.patches) {
                var oldBytes = Hex(p.original);
                var newBytes = Hex(p.replacement);
                if (p.offset > original.LongLength - oldBytes.Length)
                    throw new InvalidDataException("Patch outside DLL: " + mod.name);
                long end = p.offset + oldBytes.Length;
                foreach (var r in ranges)
                    if (p.offset < r.End && end > r.Start)
                        throw new InvalidDataException("Patch conflict: " + mod.name + " / " + r.Name);
                for (int i = 0; i < oldBytes.Length; ++i)
                    if (original[p.offset+i] != oldBytes[i])
                        throw new InvalidDataException("Original bytes do not match for " + mod.name + ".");
                ranges.Add(new Range {Start=p.offset,End=end,After=newBytes,Name=mod.name});
            }
        }
        var result = (byte[])original.Clone();
        foreach (var r in ranges) Array.Copy(r.After,0,result,r.Start,r.After.Length);
        return result;
    }
    public static string CheckPath(string path) {
        if (String.IsNullOrWhiteSpace(path)) throw new IOException("Select the game's GameAssembly.dll first.");
        path = Path.GetFullPath(path.Trim());
        if (!String.Equals(Path.GetFileName(path),"GameAssembly.dll",StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new IOException("Select the game's GameAssembly.dll.");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Symbolic links are not supported.");
        return path;
    }
    static void AtomicWrite(string path, byte[] bytes) {
        var temp = Path.Combine(Path.GetDirectoryName(path),".smm-"+Guid.NewGuid().ToString("N")+".tmp");
        try {
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static string BackupDir(string dll) {
        return Path.Combine(Path.GetDirectoryName(dll),".SurvivalistsModManager");
    }
    static State LoadState(string file) {
        var state = Json.Deserialize<State>(File.ReadAllText(file));
        if (state == null || !IsHash(state.originalSha256) || state.managedHashes == null ||
            state.managedHashes.Any(x => !IsHash(x)))
            throw new InvalidDataException("Invalid backup state.");
        return state;
    }
    public static string Inspect(string path, IList<Mod> mods) {
        var dll = CheckPath(path);
        string current = FileHash(dll);
        string dir = BackupDir(dll);
        string backup = Path.Combine(dir,"GameAssembly.original");
        string statePath = Path.Combine(dir,"state.json");
        if (File.Exists(backup) != File.Exists(statePath))
            return "Incomplete backup. Recover the original before continuing.";
        if (File.Exists(backup)) {
            var state = LoadState(statePath);
            if (!EqualHash(FileHash(backup),state.originalSha256)) return "Backup checksum mismatch.";
            if (EqualHash(current,state.originalSha256)) return "Original DLL verified. Backup available.";
            if (state.managedHashes.Any(x => EqualHash(x,current))) return "Managed DLL detected. Backup verified.";
            return "DLL changed externally. Manager will not overwrite it.";
        }
        if (mods.Any(x => EqualHash(x.sha256,current))) return "Supported original DLL detected.";
        return "Unknown DLL version. Restore your unmodified game DLL.";
    }
    public static string Apply(string path, IList<Mod> mods, bool restore) {
        var dll = CheckPath(path);
        if (!restore && mods.Count == 0) throw new InvalidOperationException("Select mods, or choose Restore original.");
        var dir = BackupDir(dll);
        var backup = Path.Combine(dir,"GameAssembly.original");
        var statePath = Path.Combine(dir,"state.json");
        if (restore && !File.Exists(backup)) throw new IOException("No manager backup exists.");
        Directory.CreateDirectory(dir);
        using (var operationLock = new FileStream(Path.Combine(dir,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
            var current = File.ReadAllBytes(dll);
            string currentHash = Hash(current);
            bool exists = File.Exists(backup);
            if (exists != File.Exists(statePath)) throw new IOException("Incomplete backup. No game DLL changed.");
            State state;
            byte[] original;
            if (exists) {
                state = LoadState(statePath);
                original = File.ReadAllBytes(backup);
                if (!EqualHash(Hash(original),state.originalSha256)) throw new IOException("Backup checksum mismatch.");
                if (!EqualHash(currentHash,state.originalSha256) && !state.managedHashes.Any(x=>EqualHash(x,currentHash)))
                    throw new IOException("Unknown DLL changes or game update. No replacement performed.");
            } else {
                if (restore) throw new IOException("No manager backup exists.");
                original = current;
                state = new State {originalSha256=currentHash,managedHashes=new string[0]};
            }
            // Validate all selected changes before creating a backup or replacing game data.
            byte[] desired = restore ? original : Build(original,mods);
            string desiredHash = Hash(desired);
            if (!EqualHash(FileHash(dll),currentHash)) throw new IOException("DLL changed during validation.");
            if (!exists) AtomicWrite(backup,original);
            // Journal before replacement, so a failed replacement leaves either known hash valid.
            state.managedHashes = state.managedHashes.Concat(new[]{currentHash,desiredHash}).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            AtomicWrite(statePath,Encoding.UTF8.GetBytes(Json.Serialize(state)));
            if (!EqualHash(FileHash(dll),currentHash)) throw new IOException("DLL changed before replacement.");
            if (!EqualHash(desiredHash,currentHash)) AtomicWrite(dll,desired);
            if (!EqualHash(FileHash(dll),desiredHash)) throw new IOException("Final checksum mismatch.");
            return desiredHash;
        }
    }
    static Mod TestMod(string id,byte[] source,int offset,string before,string after) {
        return new Mod {id=id,name=id,target="GameAssembly.dll",sha256=Hash(source),patches=new[]{new Patch{offset=offset,original=before,replacement=after}}};
    }
    public static void SelfTest() {
        var root = Path.Combine(Path.GetTempPath(),"smm-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var dll = Path.Combine(root,"GameAssembly.dll");
            var original = new byte[]{1,2,3,4,5};
            File.WriteAllBytes(dll,original);
            var first=TestMod("A",original,0,"01","AA");
            var second=TestMod("B",original,3,"04","BB");
            var bad=TestMod("C",original,0,"01","CC");
            try { Build(original,new[]{first,bad}); throw new Exception("Conflict not detected."); }
            catch (InvalidDataException) {}
            try { Build(original,new[]{TestMod("bad",original,1,"FF","00")}); throw new Exception("Byte mismatch not detected."); }
            catch (InvalidDataException) {}
            Apply(dll,new[]{first,second},false);
            if (!File.ReadAllBytes(dll).SequenceEqual(new byte[]{170,2,3,187,5})) throw new Exception("Combination failed.");
            Apply(dll,new[]{second},false);
            if (!File.ReadAllBytes(dll).SequenceEqual(new byte[]{1,2,3,187,5})) throw new Exception("Disable failed.");
            Apply(dll,new Mod[0],true);
            if (!File.ReadAllBytes(dll).SequenceEqual(original)) throw new Exception("Restore failed.");
            File.WriteAllBytes(dll,new byte[]{9,9,9});
            try { Apply(dll,new[]{first},false); throw new Exception("Unknown DLL not rejected."); }
            catch (IOException) {}
            if (!File.ReadAllBytes(dll).SequenceEqual(new byte[]{9,9,9})) throw new Exception("Unknown DLL modified.");
        } finally { Directory.Delete(root,true); }
    }
}

sealed class ManagerForm : Form {
    readonly Color background=Color.FromArgb(22,28,30), panel=Color.FromArgb(32,40,43),
        ink=Color.FromArgb(236,243,239), muted=Color.FromArgb(173,190,183), accent=Color.FromArgb(43,126,101);
    readonly TextBox pathBox=new TextBox();
    readonly ListView modList=new ListView();
    readonly Label status=new Label();
    readonly Label count=new Label();
    readonly List<Mod> mods=new List<Mod>();
    readonly string appDir=AppDomain.CurrentDomain.BaseDirectory;
    Button apply, restore;
    bool busy;
    public ManagerForm() {
        this.Icon = System.Drawing.Icon.ExtractAssociatedIcon(
        Application.ExecutablePath
        );
        Text="Survivalists Mod Manager  |  0.2.0";
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(850,570);
        MinimumSize=new Size(865,609);
        Font=new Font("Segoe UI",10);
        BackColor=background; ForeColor=ink;
        AutoScaleMode=AutoScaleMode.Font;
        Label title=LabelAt("Survivalists Mod Manager",24,18,780,42);
        title.Font=new Font("Segoe UI",23,FontStyle.Bold);
        LabelAt("Local mod library",26,62,500,24).ForeColor=muted;
        LabelAt("Game DLL",26,101,500,23);
        pathBox.SetBounds(26,128,660,31); pathBox.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
        pathBox.BackColor=panel; pathBox.ForeColor=ink; pathBox.BorderStyle=BorderStyle.FixedSingle;
        Controls.Add(pathBox);
        var browse=ButtonAt("Browse...",700,124,124,34,false);
        browse.Anchor=AnchorStyles.Top|AnchorStyles.Right;
        browse.Click+=delegate { Browse(); };
        LabelAt("Available mods",26,183,300,25);
        var import=ButtonAt("Import JSON",700,177,124,34,false);
        import.Anchor=AnchorStyles.Top|AnchorStyles.Right;
        import.Click+=delegate { Import(); };
        modList.SetBounds(26,220,798,220);
        modList.Anchor=AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
        modList.View=View.Details; modList.FullRowSelect=true; modList.CheckBoxes=true;
        modList.BackColor=panel; modList.ForeColor=ink; modList.BorderStyle=BorderStyle.FixedSingle;
        modList.Columns.Add("Mod",220); modList.Columns.Add("Version",85); modList.Columns.Add("Description",470);
        modList.ItemChecked+=delegate { UpdateCount(); };
        Controls.Add(modList);
        count.SetBounds(26,448,270,24); count.Anchor=AnchorStyles.Bottom|AnchorStyles.Left; count.ForeColor=muted; Controls.Add(count);
        apply=ButtonAt("Apply selected",26,479,202,39,true); apply.Anchor=AnchorStyles.Bottom|AnchorStyles.Left;
        restore=ButtonAt("Restore original",240,479,178,39,false); restore.Anchor=AnchorStyles.Bottom|AnchorStyles.Left;
        var check=ButtonAt("Check game DLL",430,479,165,39,false); check.Anchor=AnchorStyles.Bottom|AnchorStyles.Left;
        apply.Click+=delegate { Change(false); }; restore.Click+=delegate { Change(true); }; check.Click+=delegate { Inspect(); };
        status.SetBounds(26,528,798,35); status.Anchor=AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
        status.ForeColor=muted; status.AutoEllipsis=true; Controls.Add(status);
        pathBox.TextChanged+=delegate { status.Text="Click Check game DLL to verify compatibility."; };
        foreach(string candidate in new[]{Path.Combine(appDir,"GameAssembly.dll"),Path.Combine(Environment.CurrentDirectory,"GameAssembly.dll")})
            if(File.Exists(candidate)) {pathBox.Text=candidate;break;}
        var dir=Path.Combine(appDir,"Mods");
        if(Directory.Exists(dir)) foreach(string file in Directory.GetFiles(dir,"*.json")) {
            try { AddMod(Engine.ReadMod(file)); } catch(Exception ex) { Error(ex.Message); }
        }
        UpdateCount();
        if(File.Exists(pathBox.Text)) Inspect(); else status.Text="Select GameAssembly.dll. Close the game before applying mods.";
    }
    Label LabelAt(string text,int x,int y,int w,int h) {
        var l=new Label{Text=text,ForeColor=ink,AutoEllipsis=true}; l.SetBounds(x,y,w,h); Controls.Add(l); return l;
    }
    Button ButtonAt(string text,int x,int y,int w,int h,bool primary) {
        var b=new Button{Text=text,FlatStyle=FlatStyle.Flat,BackColor=primary?accent:panel,ForeColor=ink};
        b.FlatAppearance.BorderColor=primary?accent:Color.FromArgb(68,83,84);
        b.SetBounds(x,y,w,h); Controls.Add(b); return b;
    }
    void UpdateCount() { count.Text=modList.CheckedItems.Count+" selected / "+mods.Count+" available"; }
    void AddMod(Mod m) {
        if(mods.Any(x=>String.Equals(x.id,m.id,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Mod already loaded: "+m.name);
        mods.Add(m);
        var item=new ListViewItem(new[]{m.name,m.version??"",m.description??""}); item.Tag=m; modList.Items.Add(item);
        UpdateCount();
    }
    void Browse() {
        using(var dialog=new OpenFileDialog{Filter="GameAssembly.dll|GameAssembly.dll",Title="Select the game's GameAssembly.dll"})
            if(dialog.ShowDialog(this)==DialogResult.OK){pathBox.Text=dialog.FileName;Inspect();}
    }
    void Import() {
        using(var dialog=new OpenFileDialog{Filter="JSON mod manifests|*.json",Multiselect=true})
            if(dialog.ShowDialog(this)==DialogResult.OK) {
                int loaded=0;
                foreach(var file in dialog.FileNames) {
                    try {
                        var mod=Engine.ReadMod(file);
                        if(mods.Any(x=>String.Equals(x.id,mod.id,StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException("Mod already loaded: "+mod.name);
                        var dir=Path.Combine(appDir,"Mods"); Directory.CreateDirectory(dir);
                        var destination=Path.Combine(dir,mod.id+".json");
                        if(File.Exists(destination)) throw new IOException("A manifest already exists with that ID.");
                        File.Copy(file,destination,false);
                        AddMod(mod); loaded++;
                    } catch(Exception ex) { Error(ex.Message); }
                }
                if(loaded>0) status.Text=loaded+" mod(s) imported into the local library.";
            }
    }
    void Inspect() {
        try { status.Text=Engine.Inspect(pathBox.Text,mods); }
        catch(Exception ex) { Error(ex.Message); }
    }
    void Change(bool original) {
        if(busy) return;
        try {
            var selection=modList.CheckedItems.Cast<ListViewItem>().Select(x=>(Mod)x.Tag).ToList();
            if(!original && selection.Count==0) throw new InvalidOperationException("Select at least one mod, or restore the original.");
            string dll=Engine.CheckPath(pathBox.Text);
            string message=original?"Restore the verified original DLL?":"Apply only these mods?\n"+String.Join(", ",selection.Select(x=>x.name).ToArray());
            if(MessageBox.Show(this,"Close the game first.\n\n"+message,"Confirm changes",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes) return;
            busy=true; apply.Enabled=false; restore.Enabled=false; UseWaitCursor=true;
            Engine.Apply(dll,selection,original);
            if(original) foreach(ListViewItem item in modList.Items) item.Checked=false;
            status.Text=original?"Original DLL restored and verified.":selection.Count+" mod(s) applied and verified.";
            MessageBox.Show(this,status.Text,"Success",MessageBoxButtons.OK,MessageBoxIcon.Information);
        } catch(Exception ex) { Error(ex.Message); }
        finally {busy=false;apply.Enabled=true;restore.Enabled=true;UseWaitCursor=false;}
    }
    void Error(string text) {
        status.Text=text; MessageBox.Show(this,text,"Mod Manager",MessageBoxButtons.OK,MessageBoxIcon.Error);
    }
}
static class Program {
    [STAThread]
    static int Main(string[] args) {
        if(args.Length==1 && args[0]=="--self-test") {
            try { Engine.SelfTest(); Console.WriteLine("Self-test passed."); return 0; }
            catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new ManagerForm());
        return 0;
    }
}
