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
    static readonly Color Marrom = new Color(.45f, .27f, .13f, .4f);
    static readonly Color Rosa = new Color(1f, .2f, .6f, .4f);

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
        cor.a = .85f;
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

        if (l[1].morto > 0 || l[0].morto > 0) return;
        Vector2 r = Pos(1), eu = Pos(0);
        if (Vector2.Distance(r, eu) > 1.2f)
            rival.NetTransform.SnapTo((Vector2)rival.transform.position + (eu - r).normalized * 1.5f * dt);
        if ((ia -= dt) <= 0)
        {
            ia = 1.5f;
            if (UnityEngine.Random.value < .3f) Drenar(1);
            else if (Vector2.Distance(r, eu) < 2f) Dominar(1);
        }
    }

    static bool Botao(float x, float y, float w, float h, string texto) => GUI.Button(new Rect(x, y, w, h), texto);

    static bool Icone(float x, float y, float t, Sprite s, float espera)
    {
        var r = new Rect(x, y, t, t);
        bool toque = GUI.Button(r, "");
        var q = s.textureRect;
        float tw = s.texture.width, th = s.texture.height, m = Mathf.Max(q.width, q.height);
        float lw = t * q.width / m, lh = t * q.height / m;
        GUI.color = espera > 0 ? new Color(1, 1, 1, .35f) : Color.white;
        GUI.DrawTextureWithTexCoords(new Rect(x + (t - lw) / 2, y + (t - lh) / 2, lw, lh), s.texture,
            new Rect(q.x / tw, q.y / th, q.width / tw, q.height / th));
        GUI.color = Color.white;
        if (espera > 0) GUI.Box(new Rect(x + t * .25f, y + t * .3f, t * .5f, t * .4f), $"{Mathf.CeilToInt(espera)}s");
        return toque;
    }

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
        string eu = jazz ? "Jazzghost" : "Emilly Vick", ele = jazz ? "Emilly Vick" : "Jazzghost";
        string Estado(Lutador a) => a.morto > 0 ? $"MORTO {Mathf.CeilToInt(a.morto)}s" : $"{a.hp} HP";
        GUI.Box(new Rect(w * .25f, u * .2f, w * .5f, u * .6f), $"{eu}: {Estado(l[0])}  |  {Mathf.CeilToInt(tempo)}s  |  {ele}: {Estado(l[1])}");
        if (Botao(w * .46f, u * .9f, w * .08f, u * .6f, "Parar")) { Parar(); return; }
        float t = u * 1.6f, y = h - u * 1.8f;
        if (Icone(w * .5f - t - 10, y, t, icone, l[0].cd)) Dominar(0);
        if (Icone(w * .5f + 10, y, t, HudManager.Instance.KillButton.graphic.sprite, l[0].dcd)) Drenar(0);
    }
}
