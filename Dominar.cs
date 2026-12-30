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

    void Quadro(Sprite s, Vector2 pos, Vector2 escala, Color cor, float z)
    {
        var g = new GameObject("dominar");
        g.layer = 9;
        g.transform.SetParent(arena.transform);
        g.transform.position = new Vector3(pos.x, pos.y, z);
        g.transform.localScale = new Vector3(escala.x, escala.y, 1);
        var r = g.AddComponent<SpriteRenderer>();
        r.sprite = s;
        r.color = cor;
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
        // metade esquerda marrom (Jazz), direita rosa (Emilly)
        Quadro(branco, c + new Vector2(-40, 0), new Vector2(80, 80), Marrom, 1f);
        Quadro(branco, c + new Vector2(40, 0), new Vector2(80, 80), Rosa, 1f);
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
        var cor = (i == 0) == jazz ? Marrom : Rosa;
        cor.a = .5f;
        var p = Pos(i);
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                Quadro(branco, new Vector2(Mathf.Round(p.x) + x, Mathf.Round(p.y) + y), new Vector2(.95f, .95f), cor, .8f);
        if (Vector2.Distance(p, Pos(1 - i)) < 2f) Dano(1 - i, 10);
    }

    void Drenar(int i)
    {
        var o = l[1 - i];
        if (l[i].dcd > 0 || l[i].morto > 0 || o.morto > 0 || Vector2.Distance(Pos(0), Pos(1)) > 3f) return;
        l[i].dcd = 20;
        o.ticks = 4;
        o.tick = 3;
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
                a.tick = 3;
                a.ticks--;
                Dano(i, 5);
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
        bDrenar.SetCoolDown(l[0].dcd, 20);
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
        GUI.Box(new Rect(w * .44f, u * 1.4f, w * .12f, u * .6f), $"{Mathf.CeilToInt(tempo)}s");
        if (Botao(w * .44f, u * 2.1f, w * .12f, u * .6f, "Parar")) Parar();
    }
}
