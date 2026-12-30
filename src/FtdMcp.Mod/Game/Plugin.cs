using BrilliantSkies.Modding;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

public sealed class Plugin : GamePlugin_PostLoad
{
    public string name => "FtdMcp";
    public Version version => new(LiveOptions.Version);
    public bool AfterAllPluginsLoaded() => true;
    public void OnSave() { }

    public void OnLoad()
    {
        var obj = new GameObject("FtdMcp") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.Object.DontDestroyOnLoad(obj);
        obj.AddComponent<BuilderBehaviour>();
    }
}

public sealed class BuilderBehaviour : MonoBehaviour
{
    private readonly Designer game = new();
    private EditSession session = null!;
    private BridgeServer? bridge;
    private string? message;
    private float until;

    private void Start()
    {
        session = new EditSession(game);
        try { bridge = new BridgeServer(); }
        catch (Exception e) { Debug.LogError("FtD MCP bridge unavailable: " + e); }
    }

    private void Update()
    {
        try
        {
            game.Track();
            session.Refresh();
            bridge?.Pump(session);
            if (game.Target == null) return;
            if (Input.GetKeyDown(KeyCode.F9))
                Local("preview", Input.GetKey(KeyCode.LeftShift) ? 8 : 4);
            else if (Input.GetKeyDown(KeyCode.F10))
                Local(Input.GetKey(KeyCode.LeftShift) ? "cancel" : "apply");
            game.Draw();
        }
        catch (Exception e)
        {
            Debug.LogError("FtD MCP paused: " + e);
            enabled = false;
            bridge?.Dispose();
        }
    }

    private void Local(string action, int length = 0)
    {
        var answer = session.Execute(new Request
        {
            Action = action, Target = game.Target, PreviewId = session.PreviewId, Length = length
        });
        message = answer.Message;
        until = Time.unscaledTime + 4f;
    }

    private void OnGUI()
    {
        if (game.Target == null || session == null) return;
        string? label = session.Ship != null ? $"{session.Ship}   |   F10 build   Shift+F10 cancel"
            : session.Pending != null ? $"{session.Pending}   |   F10 load prefab   Shift+F10 cancel"
            : game.IsArmed ? "Place with the game's build control   |   Shift+F10 disarm"
            : Time.unscaledTime < until ? message : game.LiveLabel;
        if (label != null) GUI.Box(new Rect(Screen.width / 2f - 370, 60, 740, 32), "FtD MCP   |   " + label);
    }

    private void OnDestroy()
    {
        bridge?.Dispose();
        game.Dispose();
    }
}
