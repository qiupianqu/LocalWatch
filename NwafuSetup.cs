using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// Interactive helper, not part of the monitor. The SSH client owns the console
// password prompt. No passwords or private key bytes pass through this code.
internal static class NwafuSetup {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".ssh");
    static readonly string Config=Path.Combine(Root,"config");
    static readonly string Folder=Path.Combine(Root,"nwafu-localwatch");
    static readonly string Key=Path.Combine(Folder,"id_ed25519");
    static readonly string Bin=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Git",@"usr\bin");
    const string Identity="~/.ssh/nwafu-localwatch/id_ed25519";
    const string Options=" -T -o ConnectTimeout=12 -o ConnectionAttempts=1 -o ClearAllForwardings=yes"+
        " -o StrictHostKeyChecking=yes -o UpdateHostKeys=no -o ForwardAgent=no -o ForwardX11=no"+
        " -o ControlMaster=no -o ControlPath=none -o PermitLocalCommand=no -o IdentityAgent=none";
    const string PublicOnly=" -o BatchMode=yes -o IdentitiesOnly=yes -o PreferredAuthentications=publickey";
    static readonly UTF8Encoding Strict=new UTF8Encoding(false,true);

    const string Title="连接守望 · nwafu 公钥登录";
    static int Run(string exe,string args,bool interactive=false) {
        var info=new ProcessStartInfo(exe,args) { UseShellExecute=false, WorkingDirectory=Root, CreateNoWindow=!interactive };
        info.EnvironmentVariables["SSH_ASKPASS_REQUIRE"]="never";
        using(var p=Process.Start(info)) { p.WaitForExit(); return p.ExitCode; }
    }
    static void Regular(string path) {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("检测到链接路径，已停止。");
    }
    static void Prepare() {
        Regular(Root); Regular(Config);
        var user=WindowsIdentity.GetCurrent().User;
        if(!Directory.Exists(Folder)) {
            var acl=new DirectorySecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            Directory.CreateDirectory(Folder,acl);
        }
        Regular(Folder);
        CheckAccess(Directory.GetAccessControl(Folder),user);
        if(!File.Exists(Key) && !File.Exists(Key+".pub")) {
            string generator=Path.Combine(Environment.SystemDirectory,@"OpenSSH\ssh-keygen.exe");
            if(!File.Exists(generator)) generator=Path.Combine(Bin,"ssh-keygen.exe");
            if(Run(generator,"-q -t ed25519 -N \"\" -C localwatch-nwafu -f \""+Key+"\"")!=0)
                throw new IOException("密钥生成失败。请检查 OpenSSH 和目录权限。");
        }
        if(!File.Exists(Key) || !File.Exists(Key+".pub"))
            throw new IOException("密钥对不完整，未覆盖原文件。");
        Regular(Key); Regular(Key+".pub");
        PublicKey();
        var security=File.GetAccessControl(Key);
        if(!security.GetOwner(typeof(SecurityIdentifier)).Equals(user)) throw new IOException("私钥所有者不匹配。");
        // Windows OpenSSH may add explicit SYSTEM and Administrators grants.
        // Restrict only this wizard's own key, never a generic identity.
        var restricted=new FileSecurity();
        restricted.SetAccessRuleProtection(true,false);
        restricted.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,AccessControlType.Allow));
        File.SetAccessControl(Key,restricted);
        CheckAccess(File.GetAccessControl(Key),user);
    }
    static void CheckAccess(FileSystemSecurity acl,SecurityIdentifier user) {
        if(!acl.GetOwner(typeof(SecurityIdentifier)).Equals(user)) throw new IOException("密钥目录或私钥的所有者不匹配。");
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if(rule.AccessControlType==AccessControlType.Allow && !rule.IdentityReference.Equals(user)
                && (rule.FileSystemRights & FileSystemRights.ReadData)!=0)
                throw new IOException("专用密钥权限过宽，已停止。");
    }
    static string PublicKey() {
        string value=File.ReadAllText(Key+".pub",Strict).Trim();
        if(!Regex.IsMatch(value,@"\Assh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI[A-Za-z0-9+/]{43} localwatch-nwafu\z"))
            throw new InvalidDataException("公钥格式不符合预期，已停止。");
        return value;
    }
    internal static string InsertIdentity(string text) {
        var hosts=Regex.Matches(text,@"(?im)^[ \t]*Host[ \t]+nwafu[ \t]*(?:#[^\r\n]*)?(?=\r?$)");
        if(hosts.Count!=1) throw new InvalidDataException("需要唯一的 Host nwafu 配置段。");
        var at=hosts[0].Index+hosts[0].Length;
        var rest=text.Substring(at);
        var block=Regex.Split(rest,@"(?im)^[ \t]*(?:Host|Match)[ \t]+")[0];
        if(Regex.IsMatch(block,@"(?im)^[ \t]*IdentityFile[ \t]+"+Regex.Escape(Identity)+@"[ \t]*\r?$")) return text;
        if(Regex.IsMatch(block,@"(?im)^[ \t]*IdentityFile\b")) throw new InvalidDataException("已有其他密钥配置，未改动。");
        return text.Insert(at,(rest.StartsWith("\r\n")?"\r\n":"\n")+"    IdentityFile "+Identity);
    }
    static int Ssh(string flags,string command,bool interactive=false) {
        return Run(Path.Combine(Bin,"ssh.exe"),"-F \""+Config+"\""+Options+flags+" nwafu \""+command+"\"",interactive);
    }
    internal static string InstallCommand(string key) {
        return "set -eu; cd ~; umask 077; test ! -L .ssh; mkdir -p .ssh; cd .ssh; "+
            "test ! -L authorized_keys; if test -e authorized_keys; then test -f authorized_keys; test -r authorized_keys; fi; "+
            "if ! test -f authorized_keys || ! grep -Fq '"+key.Split(' ')[1]+"' authorized_keys; then "+
            "printf '\\n%s\\n' '"+key+"' >> authorized_keys; fi";
    }
    static void Install() {
        string original=Strict.GetString(File.ReadAllBytes(Config));
        string updated=InsertIdentity(original);
        if(MessageBox.Show("为 nwafu 配置 SSH 公钥登录？\n\n"+
            "向导会将专用公钥追加到该账户的 ~/.ssh/authorized_keys，验证后备份并更新本机 SSH 配置。"+
            "私钥仅保存在本机，不另设口令。请确认服务器允许使用密钥。\n\n"+
            "点“确定”后，请在 SSH 窗口输入一次服务器密码并按回车。输入时不会显示字符。"+
            "向导不接收或保存密码，不会关闭当前连接。",Title,MessageBoxButtons.OKCancel,
            MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
        string publicKey=PublicKey();
        if(updated==original && Ssh(PublicOnly,"exit 0")==0) {
            MessageBox.Show("现有配置已通过公钥登录验证，无需再次绑定。",Title);
            return;
        }
        if(Ssh(" -o PreferredAuthentications=password -o PubkeyAuthentication=no -o NumberOfPasswordPrompts=1",
            InstallCommand(publicKey),true)!=0) throw new IOException("公钥安装未确认。请检查网络、密码或账户目录权限。");
        if(Ssh(PublicOnly+" -i \""+Key+"\"","exit 0")!=0)
            throw new IOException("服务器未通过公钥验证。本机 SSH 配置未修改，请联系管理员核对公钥策略。");
        if(updated!=original) {
            string temp=Config+".tmp-"+Guid.NewGuid().ToString("N");
            string backup=Config+".before-nwafu-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            try {
                File.WriteAllText(temp,updated,Strict);
                if(Strict.GetString(File.ReadAllBytes(Config))!=original) throw new IOException("SSH 配置已变动，未覆盖。");
                File.Replace(temp,Config,backup);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        if(Ssh(PublicOnly,"exit 0")!=0) throw new IOException("专用密钥已通过验证，但默认配置复测失败。请检查 Host nwafu。");
        MessageBox.Show("验证成功。nwafu 已可用公钥登录。\n\n保留当前连接即可。新的连接会使用公钥，当前会话仍显示原来的认证方式。",Title);
    }
    [STAThread]
    static int Main(string[] args) {
        Application.EnableVisualStyles();
        bool prepareOnly=args.Length==1 && args[0]=="--prepare";
        if(args.Length!=0 && !prepareOnly) return 2;
        int status=0;
        bool created;
        try {
            using(var mutex=new Mutex(true,@"Local\LocalWatch-NwafuSetup",out created)) {
                if(!created) throw new IOException("安装向导已在运行。");
                Prepare();
                if(!prepareOnly) Install();
            }
        } catch(Exception e) {
            if(!prepareOnly) MessageBox.Show(e.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            status=1;
        }
        return status;
    }
}
