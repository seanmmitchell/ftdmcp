using FtdMcp.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdMcp.Mod;

internal sealed class PreviewMesh : IDisposable
{
    private Material? surface;
    private Mesh? cube;

    private void Initialize()
    {
        if (surface == null)
        {
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return;
            surface = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            surface.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            surface.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            surface.SetInt("_Cull", (int)CullMode.Off);
            surface.SetInt("_ZWrite", 0);
            surface.renderQueue = 3000;
            var verts = new Vector3[8];
            for (int i = 0; i < verts.Length; i++)
                verts[i] = new Vector3((i & 1) - .5f, ((i >> 1) & 1) - .5f, ((i >> 2) & 1) - .5f);
            cube = new Mesh
            {
                vertices = verts,
                colors = Enumerable.Repeat(new Color(.1f, .85f, .98f, .32f), 8).ToArray(),
                triangles = [0,1,3,0,3,2, 4,6,7,4,7,5, 0,4,5,0,5,1, 2,3,7,2,7,6,
                             0,2,6,0,6,4, 1,5,7,1,7,3]
            };
        }
    }

    public void Cell(Matrix4x4 frame, int[] p)
    {
        Initialize();
        if (cube!=null && surface!=null)
            Graphics.DrawMesh(cube,frame * Matrix4x4.TRS(new Vector3(p[0],p[1],p[2]),Quaternion.identity,
                new Vector3(.94f,.94f,.94f)),surface,0);
    }

    public void Draw(Matrix4x4 frame, Deck deck)
    {
        Initialize();
        if (cube==null || surface==null) return;
        foreach (var b in deck.Blocks())
        {
            var center = new Vector3(b.X, 0, b.Z + (b.Length - 1) * .5f);
            var scale = new Vector3(.94f, .94f, b.Length - .06f);
            Graphics.DrawMesh(cube!, frame * Matrix4x4.TRS(center, Quaternion.identity, scale), surface, 0);
        }
    }

    public void Dispose()
    {
        if (cube != null) UnityEngine.Object.Destroy(cube);
        if (surface != null) UnityEngine.Object.Destroy(surface);
    }
}
