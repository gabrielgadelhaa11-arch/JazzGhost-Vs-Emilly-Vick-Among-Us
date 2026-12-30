using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

[BepInPlugin("dominar.duelo", "Dominar", "0.1.0")]
public class DominarPlugin : BasePlugin
{
    public override void Load() => AddComponent<Duelo>();
}

public class Duelo : MonoBehaviour
{
    public Duelo(IntPtr p) : base(p) { }

    class Lutador { public int hp = 100, ticks; public float cd, dcd, morto, tick; }

    // território em grade: cada célula tem um único dono, então nada se sobrepõe
    const int PX = 8;            // pixels por célula (1 unidade)
    bool[] dono;                 // true = Jazzghost
    int larg, alt, deJazz;
    Vector2 origem;
    Texture2D mapa;
    SpriteRenderer clarao;
    float brilho;

    Lutador[] l;                 // 0 = você, 1 = rival
    PlayerControl rival;
    GameObject arena;
    Sprite branco, rosa, marrom, icone;
    float tempo, ia;
    bool jazz = true;            // seu lado
    static readonly Color Marrom = new Color(.45f, .25f, .08f, .32f);
    static readonly Color Rosa = new Color(1f, .2f, .6f, .22f);

    static bool Freeplay() => AmongUsClient.Instance && ShipStatus.Instance && PlayerControl.LocalPlayer
        && AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay;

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

    ActionButton bDominar, bDrenar;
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

    void Comecar()
    {
        rival = null;
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p != PlayerControl.LocalPlayer) { rival = p; break; }
        if (!rival) return;

        if (arena) Destroy(arena);
        arena = new GameObject("arena");
        parte = 50;
        if (!branco)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, Color.white);
            t.Apply();
            branco = Fazer(t, 1);
            rosa = Carregar("rosa.png", 3);
            icone = Carregar("dominar.png", 1);
            marrom = Carregar("marrom.png", 1.5f);
        }
        Vector2 c = PlayerControl.LocalPlayer.GetTruePosition();
        CriarMapa();
        Quadro(marrom, c + new Vector2(-2.5f, 0), Vector2.one, Color.white, .9f);
        Quadro(rosa, c + new Vector2(2.5f, 0), Vector2.one, Color.white, .9f);
        rival.NetTransform.SnapTo(c + new Vector2(2, 0));
        l = new[] { new Lutador(), new Lutador() };
        nomeEu = PlayerControl.LocalPlayer.Data.PlayerName;
        nomeRival = rival.Data.PlayerName;
        var k = HudManager.Instance.KillButton.graphic.sprite;
        var t2 = icone.texture;
        var ic = Fazer(t2, Mathf.Max(k.bounds.size.x, k.bounds.size.y) * t2.width / Mathf.Max(t2.width, t2.height));
        bDominar = Clonar("DOMINAR", ic, (Action)(() => Dominar(0)));
        bDrenar = Clonar("DRENAR", null, (Action)(() => Drenar(0)));
        tempo = 200;
    }

    void Dano(int i, int v)
    {
        var a = l[i];
        if (a.morto > 0) return;
        a.hp = Math.Max(0, a.hp - v);
        if (a.hp == 0) { a.morto = 10; a.ticks = 0; }
    }

    Vector2 Pos(int i) => (i == 0 ? PlayerControl.LocalPlayer : rival).GetTruePosition();

    void Dominar(int i)
    {
        if (l[i].cd > 0 || l[i].morto > 0) return;
        l[i].cd = 4;
        var p = Pos(i);
        int cx = Mathf.FloorToInt(p.x - origem.x), cy = Mathf.FloorToInt(p.y - origem.y);
        Conquistar(cx, cy, (i == 0) == jazz);
        var alvo = Pos(1 - i) - origem;
        if (Math.Abs(Mathf.FloorToInt(alvo.x) - cx) <= 1 && Math.Abs(Mathf.FloorToInt(alvo.y) - cy) <= 1) Dano(1 - i, 10);
    }

    void Drenar(int i)
    {
        var o = l[1 - i];
        if (l[i].dcd > 0 || l[i].morto > 0 || o.morto > 0 || Vector2.Distance(Pos(0), Pos(1)) > 3f) return;
        l[i].dcd = 5;
        o.ticks = 5;   // 5 ticks de 1s
        o.tick = 1;
    }

    void Parar()
    {
        l = null;
        if (bDominar) Destroy(bDominar.gameObject);
        if (bDrenar) Destroy(bDrenar.gameObject);
        if (PlayerControl.LocalPlayer) PlayerControl.LocalPlayer.cosmetics.SetName(nomeEu);
        if (rival) { rival.cosmetics.SetName(nomeRival); rival.MyPhysics.body.velocity = Vector2.zero; }
        if (arena) Destroy(arena);
        if (PlayerControl.LocalPlayer) PlayerControl.LocalPlayer.moveable = true;
    }

    void Update()
    {
        if (l == null) return;
        if (!Freeplay() || !rival) { Parar(); return; }
        float dt = Time.deltaTime;
        tempo -= dt;
        if (tempo <= 0) { Parar(); return; }
        Animar(dt);

        for (int i = 0; i < 2; i++)
        {
            var a = l[i];
            a.cd = Mathf.Max(0, a.cd - dt);
            a.dcd = Mathf.Max(0, a.dcd - dt);
            if (a.morto > 0)
            {
                a.morto -= dt;
                if (a.morto <= 0) a.hp = 100;
            }
            else if (a.ticks > 0 && (a.tick -= dt) <= 0)
            {
                a.tick = 1;
                a.ticks--;
                Dano(i, 4);
            }
        }
        PlayerControl.LocalPlayer.moveable = l[0].morto <= 0;
        for (int i = 0; i < 2; i++)
        {
            string nome = (i == 0) == jazz ? "Jazzghost" : "Emilly Vick";
            string vida = l[i].morto > 0 ? $"MORTO {Mathf.CeilToInt(l[i].morto)}s" : $"{l[i].hp} HP";
            (i == 0 ? PlayerControl.LocalPlayer : rival).cosmetics.SetName($"{nome}\n{vida}");
        }
        bDominar.SetCoolDown(l[0].cd, 4);
        bDrenar.SetCoolDown(l[0].dcd, 5);
        bDominar.SetEnabled();
        bDrenar.SetEnabled();

        Vector2 r = Pos(1), eu = Pos(0);
        bool anda = l[0].morto <= 0 && l[1].morto <= 0 && Vector2.Distance(r, eu) > 1.2f;
        rival.MyPhysics.body.velocity = anda ? (eu - r).normalized * 1.8f : Vector2.zero;
        if (l[1].morto > 0 || l[0].morto > 0) return;
        if ((ia -= dt) <= 0)
        {
            ia = 1.5f;
            if (UnityEngine.Random.value < .3f) Drenar(1);
            else if (Vector2.Distance(r, eu) < 2f) Dominar(1);
        }
    }

    static bool Botao(float x, float y, float w, float h, string texto) => GUI.Button(new Rect(x, y, w, h), texto);

    void OnGUI()
    {
        if (!Freeplay()) return;
        float w = Screen.width, h = Screen.height, u = h / 10f;
        GUI.skin.button.fontSize = GUI.skin.box.fontSize = (int)(u * .3f);

        if (l == null)
        {
            if (Botao(w * .3f, u * .2f, w * .18f, u, jazz ? "Lado: Jazzghost" : "Lado: Emilly")) jazz = !jazz;
            if (Botao(w * .52f, u * .2f, w * .18f, u, "COMEÇAR")) Comecar();
            return;
        }
        int jz = jazz ? parte : 100 - parte;
        GUI.Box(new Rect(w * .32f, u * .7f, w * .36f, u * .6f), $"Jazzghost {jz}%  |  {100 - jz}% Emilly");
        float pj = 100f * deJazz / (larg * alt);
        GUI.Box(new Rect(w * .3f, u * .2f, w * .4f, u * .6f), $"Jazzghost {pj:0.0}%  |  {100 - pj:0.0}% Emilly");
        GUI.color = new Color(1f, .25f, .65f);
        GUI.DrawTexture(new Rect(w * .3f, u * .85f, w * .4f, u * .2f), Texture2D.whiteTexture);
        GUI.color = new Color(.62f, .36f, .12f);
        GUI.DrawTexture(new Rect(w * .3f, u * .85f, w * .4f * pj / 100f, u * .2f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        GUI.Box(new Rect(w * .44f, u * 1.4f, w * .12f, u * .6f), $"{Mathf.CeilToInt(tempo)}s");
        if (Botao(w * .44f, u * 2.1f, w * .12f, u * .6f, "Parar")) Parar();
    }
}
