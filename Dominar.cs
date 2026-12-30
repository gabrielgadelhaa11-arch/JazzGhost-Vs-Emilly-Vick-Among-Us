using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Hazel;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

[BepInPlugin("dominar.online", "Dominar Online", "0.2.0")]
public class DominarPlugin : BasePlugin
{
    public override void Load()
    {
        Duelo.MaxPorTime = Config.Bind("Times", "MaximoPorTime", 8, "Maximo de jogadores em cada time (1 a 8)");
        Duelo.I = AddComponent<Duelo>();
        new Harmony("dominar.online").PatchAll();
    }
}

// minimo de 2 jogadores (veio do EndlessMod)
[HarmonyPatch(typeof(GameStartManager), "Start")]
static class MinStart { static void Postfix(GameStartManager __instance) => __instance.MinPlayers = 2; }
[HarmonyPatch(typeof(GameStartManager), "Update")]
static class MinUpdate { static void Prefix(GameStartManager __instance) => __instance.MinPlayers = 2; }

// partida nao termina antes do duelo acabar
[HarmonyPatch(typeof(LogicGameFlowNormal), "CheckEndCriteria")]
static class SemFim { static bool Prefix() => Duelo.PodeAcabar; }
[HarmonyPatch(typeof(LogicGameFlowHnS), "CheckEndCriteria")]
static class SemFimHnS { static bool Prefix() => Duelo.PodeAcabar; }

// sem kill normal nem reuniao durante o duelo (a kill normal ignorava o cooldown)
[HarmonyPatch(typeof(PlayerControl), "CmdCheckMurder")]
static class SemKill { static bool Prefix() => !Duelo.Ativo; }
[HarmonyPatch(typeof(PlayerControl), "CmdReportDeadBody")]
static class SemReuniao { static bool Prefix() => !Duelo.Ativo; }

// lobby "modded": o servidor aceita o RPC do mod; todos precisam ter o mod
[HarmonyPatch(typeof(Constants), "GetBroadcastVersion")]
static class Versao { static void Postfix(ref int __result) => __result += 25; }

[HarmonyPatch(typeof(PlayerControl), "HandleRpc")]
static class ReceberRpc
{
    static bool Prefix(PlayerControl __instance, byte callId, MessageReader reader)
    {
        if (callId != Duelo.RPC) return true;
        Duelo.I.Receber(__instance, reader);
        return false;
    }
}

public class Duelo : MonoBehaviour
{
    public Duelo(IntPtr p) : base(p) { }

    public const byte RPC = 213;
    const byte INICIO = 0, ACAO = 1, CONQUISTA = 2, ESTADO = 3;
    public static Duelo I;
    public static BepInEx.Configuration.ConfigEntry<int> MaxPorTime;
    bool menuAberto;
    float procurar;
    public static bool Ativo => I && Online();   // vale desde o inicio da partida
    public static bool PodeAcabar => I && I.acabou;

    class Lutador
    {
        public PlayerControl p;
        public bool jazz;
        public int hp = 100, ticks;
        public float cd, dcd, kcd, morto, tick;
        public string nome;
        public SpriteRenderer fundo, barra;
    }

    readonly Dictionary<byte, Lutador> l = new Dictionary<byte, Lutador>();
    bool rodando, acabou;
    float espera, envio, fim;

    // território em grade: cada célula tem um único dono, então nada se sobrepõe
    const int PX = 8;            // pixels por célula (1 unidade)
    bool[] dono;                 // true = Jazzghost
    int larg, alt, deJazz;
    Vector2 origem;
    Texture2D mapa;
    SpriteRenderer clarao;
    float brilho;

    GameObject arena;
    Sprite branco, rosa, marrom, icone;
    float tempo, aviso;

    static bool Online() => AmongUsClient.Instance && ShipStatus.Instance && PlayerControl.LocalPlayer
        && AmongUsClient.Instance.IsGameStarted && AmongUsClient.Instance.NetworkMode != NetworkModes.FreePlay;

    static bool Host => AmongUsClient.Instance.AmHost;

    static Sprite Fazer(Texture2D t, float largura)
    {
        t.hideFlags = HideFlags.HideAndDontSave;
        var s = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(.5f, .5f), t.width / largura);
        s.hideFlags = HideFlags.HideAndDontSave;
        return s;
    }

    static Sprite Carregar(string nome, float largura)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(nome);
        var m = new MemoryStream();
        s.CopyTo(m);
        var t = new Texture2D(2, 2);
        ImageConversion.LoadImage(t, m.ToArray());
        return Fazer(t, largura);
    }

    SpriteRenderer Quadro(Sprite s, Vector2 pos, Vector2 escala, Color cor, float z)
    {
        var g = new GameObject("dominar");
        g.layer = 9;
        g.transform.SetParent(arena.transform);
        g.transform.position = new Vector3(pos.x, pos.y, z);
        g.transform.localScale = new Vector3(escala.x, escala.y, 1);
        var r = g.AddComponent<SpriteRenderer>();
        r.sprite = s;
        r.color = cor;
        return r;
    }

    void CriarMapa()
    {
        // limites do mapa = todas as salas juntas
        var salas = ShipStatus.Instance.AllRooms;
        Bounds b = default;
        bool tem = false;
        foreach (var sala in salas)
        {
            if (!sala || !sala.roomArea) continue;
            if (!tem) { b = sala.roomArea.bounds; tem = true; }
            else b.Encapsulate(sala.roomArea.bounds);
        }
        if (!tem) b = new Bounds(PlayerControl.LocalPlayer.transform.position, new Vector3(40, 24, 0));

        larg = Mathf.CeilToInt(b.size.x);
        larg += larg % 2;        // par, para começar 50/50 exato
        alt = Mathf.CeilToInt(b.size.y);
        origem = new Vector2(b.center.x - larg / 2f, b.center.y - alt / 2f);
        dono = new bool[larg * alt];
        deJazz = 0;
        for (int x = 0; x < larg; x++)
            for (int y = 0; y < alt; y++)
                if (dono[y * larg + x] = x < larg / 2) deJazz++;

        if (mapa) Destroy(mapa);
        mapa = new Texture2D(larg * PX, alt * PX);
        mapa.wrapMode = TextureWrapMode.Clamp;
        for (int x = 0; x < larg; x++)
            for (int y = 0; y < alt; y++)
                Pintar(x, y);
        mapa.Apply();
        var spr = Fazer(mapa, larg);
        Quadro(spr, origem + new Vector2(larg, alt) / 2f, Vector2.one, Color.white, 1f);
        clarao = Quadro(branco, origem, new Vector2(3, 3), Color.clear, .8f);
        brilho = 0;
    }

    // borda forte só onde o território encontra o inimigo ou o fim do mapa
    bool Fronteira(int x, int y, bool d) => x < 0 || y < 0 || x >= larg || y >= alt || dono[y * larg + x] != d;

    void Pintar(int x, int y)
    {
        bool d = dono[y * larg + x];
        Color cor = d ? new Color(.62f, .36f, .12f) : new Color(1f, .25f, .65f);
        bool e = Fronteira(x - 1, y, d), di = Fronteira(x + 1, y, d), bx = Fronteira(x, y - 1, d), c = Fronteira(x, y + 1, d);
        for (int px = 0; px < PX; px++)
            for (int py = 0; py < PX; py++)
            {
                bool borda = (e && px < 2) || (di && px >= PX - 2) || (bx && py < 2) || (c && py >= PX - 2);
                cor.a = borda ? .95f : (px == 0 || py == 0) ? .38f : .27f;   // linhas finas da grade
                mapa.SetPixel(x * PX + px, y * PX + py, cor);
            }
    }

    // conquista o quadrado 3x3 em volta da célula (cx, cy)
    void Conquistar(int cx, int cy, bool jz)
    {
        for (int x = cx - 1; x <= cx + 1; x++)
            for (int y = cy - 1; y <= cy + 1; y++)
            {
                if (x < 0 || y < 0 || x >= larg || y >= alt || dono[y * larg + x] == jz) continue;
                dono[y * larg + x] = jz;
                deJazz += jz ? 1 : -1;
            }
        // repinta também os vizinhos, para as bordas se juntarem
        for (int x = Math.Max(0, cx - 2); x <= Math.Min(larg - 1, cx + 2); x++)
            for (int y = Math.Max(0, cy - 2); y <= Math.Min(alt - 1, cy + 2); y++)
                Pintar(x, y);
        mapa.Apply();
        clarao.transform.position = new Vector3(origem.x + cx + .5f, origem.y + cy + .5f, .8f);
        brilho = .4f;
    }

    void Animar(float dt)
    {
        brilho = Mathf.Max(0, brilho - dt);
        clarao.color = new Color(1, 1, 1, brilho * 1.8f);
    }

    ActionButton bDominar, bDrenar, bKill;
    string nomeEu, nomeRival;

    ActionButton Clonar(string texto, Sprite sprite, Action acao)
    {
        var kill = HudManager.Instance.KillButton;
        var g = Instantiate(kill.gameObject, kill.transform.parent);
        var b = g.GetComponent<ActionButton>();
        if (sprite) b.graphic.sprite = sprite;
        var tradutor = b.buttonLabelText.GetComponent<TextTranslatorTMP>();
        if (tradutor) Destroy(tradutor);
        b.OverrideText(texto);
        var toque = g.GetComponent<PassiveButton>();
        toque.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        toque.OnClick.AddListener(acao);
        g.SetActive(true);
        b.graphic.enabled = true;
        return b;
    }

    static MessageWriter Abrir(byte tipo)
    {
        var w = AmongUsClient.Instance.StartRpcImmediately(PlayerControl.LocalPlayer.NetId, RPC, SendOption.Reliable, -1);
        w.Write(tipo);
        return w;
    }
    static void Enviar(MessageWriter w) => AmongUsClient.Instance.FinishRpcImmediately(w);

    static PlayerControl Achar(byte id)
    {
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p.PlayerId == id) return p;
        return null;
    }

    // host: sorteia os times e avisa todo mundo
    void Sortear()
    {
        var ids = new List<byte>();
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p.Data != null && !p.Data.Disconnected) ids.Add(p.PlayerId);
        if (ids.Count < 2) return;
        for (int i = ids.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            (ids[i], ids[j]) = (ids[j], ids[i]);
        }
        var w = Abrir(INICIO);
        // sobrando gente alem do limite, os ultimos do sorteio so assistem
        int vagas = Mathf.Clamp(MaxPorTime.Value, 1, 8) * 2;
        if (ids.Count > vagas) ids.RemoveRange(vagas, ids.Count - vagas);
        w.Write((byte)ids.Count);
        for (int i = 0; i < ids.Count; i++) { w.Write(ids[i]); w.Write(i % 2 == 0); }
        Enviar(w);
        var times = new List<(byte, bool)>();
        for (int i = 0; i < ids.Count; i++) times.Add((ids[i], i % 2 == 0));
        Comecar(times);
    }

    void Comecar(List<(byte, bool)> times)
    {
        Parar();
        arena = new GameObject("arena");
        if (!branco)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, Color.white);
            t.Apply();
            branco = Fazer(t, 1);
            rosa = Carregar("rosa.png", 3);
            marrom = Carregar("marrom.png", 1.5f);
            icone = Carregar("dominar.png", 1);
        }
        CriarMapa();
        var centro = origem + new Vector2(larg, alt) / 2f;
        Quadro(marrom, centro + new Vector2(-2.5f, 0), Vector2.one, Color.white, .9f);
        Quadro(rosa, centro + new Vector2(2.5f, 0), Vector2.one, Color.white, .9f);
        foreach (var (id, jz) in times)
        {
            var p = Achar(id);
            if (!p) continue;
            var a = new Lutador { p = p, jazz = jz, nome = p.Data.PlayerName };
            a.fundo = Quadro(branco, centro, new Vector2(1.04f, .18f), Color.black, -5);
            a.barra = Quadro(branco, centro, new Vector2(1, .12f), Color.green, -5.1f);
            p.cosmetics.SetName(jz ? "Jazzghost" : "Emilly Vick");
            l[id] = a;
        }
        var k = HudManager.Instance.KillButton.graphic.sprite;
        var tx = icone.texture;
        var ic = Fazer(tx, Mathf.Max(k.bounds.size.x, k.bounds.size.y) * tx.width / Mathf.Max(tx.width, tx.height));
        if (l.ContainsKey(PlayerControl.LocalPlayer.PlayerId))   // quem so assiste nao ganha botoes
        {
            bDominar = Clonar("DOMINAR", ic, (Action)(() => Pedir(0)));
            bDrenar = Clonar("DRENAR", null, (Action)(() => Pedir(1)));
            bKill = Clonar("KILL", null, (Action)(() => Pedir(2)));
        }
        aviso = 5;
        tempo = 200;
        rodando = true;
    }

    void Pedir(byte acao)
    {
        if (!rodando || !l.TryGetValue(PlayerControl.LocalPlayer.PlayerId, out var a)) return;
        if (a.morto > 0 || (acao == 0 ? a.cd : acao == 1 ? a.dcd : a.kcd) > 0) return;
        if (acao != 0 && Alvo(a, acao == 2 ? 1.6f : 3f) == null) return;
        if (Host) Executar(a, acao);
        else
        {
            if (acao == 0) a.cd = 4; else if (acao == 1) a.dcd = 5; else a.kcd = 5;   // trava na hora, sem clique duplo
            var w = Abrir(ACAO);
            w.Write(acao);
            Enviar(w);
        }
    }

    // inimigo vivo mais perto (alcance 3)
    Lutador Alvo(Lutador eu, float dist = 3f)
    {
        Lutador melhor = null;
        foreach (var o in l.Values)
        {
            if (o.jazz == eu.jazz || o.morto > 0 || !o.p) continue;
            float d = Vector2.Distance(eu.p.GetTruePosition(), o.p.GetTruePosition());
            if (d <= dist) { dist = d; melhor = o; }
        }
        return melhor;
    }

    // so o host decide: cooldown e alcance sao checados aqui
    void Executar(Lutador a, byte acao)
    {
        if (a.morto > 0 || !a.p) return;
        if (acao == 0)
        {
            if (a.cd > 0) return;
            a.cd = 4;
            var p = a.p.GetTruePosition() - origem;
            int cx = Mathf.FloorToInt(p.x), cy = Mathf.FloorToInt(p.y);
            Conquistar(cx, cy, a.jazz);
            var w = Abrir(CONQUISTA);
            w.Write(cx); w.Write(cy); w.Write(a.jazz);
            Enviar(w);
            foreach (var o in l.Values)
            {
                if (o.jazz == a.jazz || !o.p) continue;
                var q = o.p.GetTruePosition() - origem;
                if (Math.Abs(Mathf.FloorToInt(q.x) - cx) <= 1 && Math.Abs(Mathf.FloorToInt(q.y) - cy) <= 1) Dano(o, 10);
            }
        }
        else if (acao == 2)
        {
            var o = Alvo(a, 1.6f);
            if (a.kcd > 0 || o == null) return;
            a.kcd = 5;
            Dano(o, 25);
        }
        else if (acao == 1)
        {
            var o = Alvo(a);
            if (a.dcd > 0 || o == null) return;
            a.dcd = 5;
            o.ticks = 5;
            o.tick = 1;
        }
    }

    void Dano(Lutador a, int v)
    {
        if (a.morto > 0) return;
        a.hp = Math.Max(0, a.hp - v);
        if (a.hp == 0) { a.morto = 10; a.ticks = 0; }
    }

    public void Receber(PlayerControl de, MessageReader r)
    {
        byte tipo = r.ReadByte();
        if (tipo == ACAO)
        {
            byte acao = r.ReadByte();
            if (Host && rodando && l.TryGetValue(de.PlayerId, out var a)) Executar(a, acao);
            return;
        }
        if (de.OwnerId != AmongUsClient.Instance.HostId) return;
        if (tipo == INICIO)
        {
            var times = new List<(byte, bool)>();
            for (int n = r.ReadByte(); n > 0; n--)
            {
                byte id = r.ReadByte();
                times.Add((id, r.ReadBoolean()));
            }
            Comecar(times);
        }
        else if (!rodando) return;
        else if (tipo == CONQUISTA)
        {
            int cx = r.ReadInt32(), cy = r.ReadInt32();
            Conquistar(cx, cy, r.ReadBoolean());
        }
        else if (tipo == ESTADO)
        {
            tempo = r.ReadSingle();
            for (int n = r.ReadByte(); n > 0; n--)
            {
                byte id = r.ReadByte();
                int hp = r.ReadByte();
                float morto = r.ReadSingle(), cd = r.ReadSingle(), dcd = r.ReadSingle(), kcd = r.ReadSingle();
                if (l.TryGetValue(id, out var a)) { a.hp = hp; a.morto = morto; a.cd = cd; a.dcd = dcd; a.kcd = kcd; }
            }
        }
    }

    void Parar()
    {
        rodando = false;
        foreach (var a in l.Values)
            if (a.p) a.p.cosmetics.SetName(a.nome);
        l.Clear();
        if (bDominar) Destroy(bDominar.gameObject);
        if (bDrenar) Destroy(bDrenar.gameObject);
        if (bKill) Destroy(bKill.gameObject);
        if (arena) Destroy(arena);
        if (PlayerControl.LocalPlayer) PlayerControl.LocalPlayer.moveable = true;
    }

    void Update()
    {
        if (!Online())
        {
            if (rodando) Parar();
            acabou = false;
            espera = fim = 0;
            return;
        }
        float dt = Time.deltaTime;
        if (!rodando)
        {
            // espera a intro e sorteia sozinho
            if (Host && !acabou && (espera += dt) > 10) Sortear();
            if (acabou) fim -= dt;
            return;
        }
        Animar(dt);
        aviso -= dt;
        tempo -= dt;
        foreach (var a in l.Values)
        {
            a.cd = Mathf.Max(0, a.cd - dt);
            a.dcd = Mathf.Max(0, a.dcd - dt);
            a.kcd = Mathf.Max(0, a.kcd - dt);
            bool estava = a.morto > 0;
            a.morto = Mathf.Max(0, a.morto - dt);
            if (!Host) continue;
            if (estava && a.morto <= 0) a.hp = 100;
            if (a.ticks > 0 && (a.tick -= dt) <= 0) { a.tick = 1; a.ticks--; Dano(a, 4); }
        }
        if (Host && (envio -= dt) <= 0)
        {
            envio = .2f;
            var w = Abrir(ESTADO);
            w.Write(tempo);
            w.Write((byte)l.Count);
            foreach (var kv in l)
            {
                var a = kv.Value;
                w.Write(kv.Key); w.Write((byte)a.hp); w.Write(a.morto); w.Write(a.cd); w.Write(a.dcd); w.Write(a.kcd);
            }
            Enviar(w);
        }
        if (tempo <= 0)
        {
            float pj = 100f * deJazz / (larg * alt);
            resultado = pj > 50 ? "JAZZGHOST VENCEU" : pj < 50 ? "EMILLY VENCEU" : "EMPATE";
            Parar();
            acabou = true;     // libera o fim da partida
            fim = 8;
        }
    }

    void LateUpdate()
    {
        if (!rodando) return;
        HudManager.Instance.KillButton.gameObject.SetActive(false);
        foreach (var a in l.Values)
        {
            if (!a.p) { a.fundo.enabled = a.barra.enabled = false; continue; }
            var pos = a.p.transform.position;
            float v = a.hp / 100f;
            a.fundo.transform.position = new Vector3(pos.x, pos.y + 1.15f, pos.z - 1);
            a.barra.transform.position = new Vector3(pos.x - (1 - v) / 2f, pos.y + 1.15f, pos.z - 1.01f);
            a.barra.transform.localScale = new Vector3(v, .12f, 1);
            a.barra.color = v > .5f ? Color.green : v > .25f ? Color.yellow : Color.red;
        }
        if (!l.TryGetValue(PlayerControl.LocalPlayer.PlayerId, out var eu)) return;
        PlayerControl.LocalPlayer.moveable = eu.morto <= 0;
        bDominar.SetCoolDown(eu.cd, 4);
        bDrenar.SetCoolDown(eu.dcd, 5);
        if (eu.morto <= 0 && eu.cd <= 0) bDominar.SetEnabled(); else bDominar.SetDisabled();
        // so acende com inimigo perto
        if (eu.morto <= 0 && eu.dcd <= 0 && Alvo(eu) != null) bDrenar.SetEnabled(); else bDrenar.SetDisabled();
        bKill.SetCoolDown(eu.kcd, 5);
        if (eu.morto <= 0 && eu.kcd <= 0 && Alvo(eu, 1.6f) != null) bKill.SetEnabled(); else bKill.SetDisabled();
    }

    string resultado;

    // painel "Times" que aparece pro host com o menu do monitor aberto
    void PainelTimes()
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || c.IsGameStarted) { menuAberto = false; return; }
        if (Time.time > procurar)
        {
            procurar = Time.time + .3f;
            menuAberto = UnityEngine.Object.FindObjectOfType<GameSettingMenu>();
        }
        if (!menuAberto) return;
        float w = Screen.width, u = Screen.height / 10f;
        GUI.skin.box.fontSize = GUI.skin.button.fontSize = (int)(u * .35f);
        int n = Mathf.Clamp(MaxPorTime.Value, 1, 8);
        GUI.Box(new Rect(w * .3f, u * 8.9f, w * .4f, u * .9f), $"TIMES: máx. {n} por time");
        if (GUI.Button(new Rect(w * .22f, u * 8.9f, w * .08f, u * .9f), "-")) MaxPorTime.Value = Mathf.Max(1, n - 1);
        if (GUI.Button(new Rect(w * .7f, u * 8.9f, w * .08f, u * .9f), "+")) MaxPorTime.Value = Mathf.Min(8, n + 1);
    }

    void OnGUI()
    {
        PainelTimes();
        if (!Online()) return;
        float w = Screen.width, u = Screen.height / 10f;
        GUI.skin.box.fontSize = (int)(u * .3f);
        if (!rodando)
        {
            if (acabou && fim > 0) GUI.Box(new Rect(w * .3f, u * 2, w * .4f, u * .7f), resultado ?? "FIM");
            return;
        }
        if (aviso > 0 && l.TryGetValue(PlayerControl.LocalPlayer.PlayerId, out var eu))
        {
            GUI.skin.box.fontSize = (int)(u * .8f);
            GUI.skin.box.alignment = TextAnchor.MiddleCenter;
            GUI.color = eu.jazz ? new Color(1f, .65f, .25f) : new Color(1f, .45f, .75f);
            GUI.Box(new Rect(0, 0, w, u * 10), "Sua função é\n" + (eu.jazz ? "TIME JAZZ" : "TIME EMILLY"));
            GUI.color = Color.white;
            return;
        }
        float pj = 100f * deJazz / (larg * alt);
        GUI.Box(new Rect(w * .3f, u * .2f, w * .4f, u * .6f), $"Jazzghost {pj:0.0}%  |  {100 - pj:0.0}% Emilly");
        GUI.color = new Color(1f, .25f, .65f);
        GUI.DrawTexture(new Rect(w * .3f, u * .85f, w * .4f, u * .2f), Texture2D.whiteTexture);
        GUI.color = new Color(.62f, .36f, .12f);
        GUI.DrawTexture(new Rect(w * .3f, u * .85f, w * .4f * pj / 100f, u * .2f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        GUI.Box(new Rect(w * .44f, u * 1.2f, w * .12f, u * .6f), $"{Mathf.CeilToInt(tempo)}s");
    }
}
