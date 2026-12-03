using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Procedurally builds a Turrell-style skyspace: a dome with a circular oculus,
/// a cylindrical wall, a thin cove strip at the wall/dome junction, a floor and a
/// shallow central pool. Every part is a surface of revolution with inward/up-facing
/// normals and meaningful UVs, so shaders get coordinates for free:
///
///   Dome:  uv.x = azimuth (0..1), uv.y = elevation (0 = rim/springline, 1 = oculus edge)
///   Wall:  uv.x = azimuth,        uv.y = height (0 = floor, 1 = top of wall)
///   Cove:  uv.x = azimuth,        uv.y = 0..1 across the strip
///   Floor: uv.x = azimuth,        uv.y = r / radius  (polar, great for concentric rings)
///
/// Parts are created as child objects so each can take its own material.
/// Rebuilds live in the editor when any value changes; also on enable at runtime.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class SkyspaceGenerator : MonoBehaviour
{
    [Header("Dome")]
    [Tooltip("Horizontal radius of the room and dome (metres).")]
    [Min(1f)] public float radius = 12f;
    [Tooltip("Vertical height of the dome above the wall. Equal to radius = true hemisphere; lower = shallower dome.")]
    [Min(0.1f)] public float domeHeight = 12f;
    [Tooltip("Radius of the circular opening at the top (metres).")]
    [Min(0.1f)] public float oculusRadius = 2.5f;
    [Range(16, 256)] public int radialSegments = 128;
    [Range(4, 128)] public int domeRings = 64;

    [Header("Wall")]
    [Min(0f)] public float wallHeight = 3f;
    [Range(1, 16)] public int wallRings = 2;

    [Header("Cove (light strip at the wall/dome junction)")]
    public bool buildCove = true;
    [Min(0.01f)] public float coveHeight = 0.08f;
    [Tooltip("How far the strip sits in front of the wall, to avoid z-fighting.")]
    [Min(0.001f)] public float coveInset = 0.03f;

    [Header("Floor")]
    [Range(1, 64)] public int floorRings = 16;
    [Tooltip("Radius of the shallow central pool. 0 = no pool.")]
    [Min(0f)] public float poolRadius = 1.5f;
    [Min(0f)] public float poolDepth = 0.05f;
    [Tooltip("Adds MeshColliders to the floor and pool (needed later for landing/impact sounds).")]
    public bool floorCollider = true;
    [Tooltip("Adds a MeshCollider to the wall so the player can't walk out of the room.")]
    public bool wallCollider = true;
    [Tooltip("Adds a MeshCollider to the dome, so the player can't leave when the wall height is 0.")]
    public bool domeCollider = true;

    [Header("Sun shadows")]
    [Tooltip("Adds invisible shadow-only copies of the dome and wall, so a directional light only gets in through the oculus. Costs a shadow pass.")]
    public bool sunShadowProxy = false;
    [Tooltip("Any Lit material with Render Face = Both (e.g. a copy of URP/Lit). Never visible; only its shadow pass is used.")]
    public Material shadowProxyMaterial;

    [Header("Materials")]
    public Material domeMaterial;
    public Material wallMaterial;
    public Material coveMaterial;
    public Material floorMaterial;
    public Material poolMaterial;

    /// <summary>World-space height (relative to this object) of the oculus edge. Useful for sizing the climbing structure.</summary>
    public float OculusHeight => wallHeight + domeHeight * Mathf.Cos(OculusTheta);

    float OculusTheta => Mathf.Asin(Mathf.Clamp(oculusRadius / radius, 0.001f, 0.999f));

    struct ProfilePoint
    {
        public float r, y, nr, ny, v;
        public ProfilePoint(float r, float y, float nr, float ny, float v)
        { this.r = r; this.y = y; this.nr = nr; this.ny = ny; this.v = v; }
    }

    void OnEnable() => Rebuild();

#if UNITY_EDITOR
    void OnValidate()
    {
        // Creating objects inside OnValidate is not allowed, so defer to the next editor tick.
        UnityEditor.EditorApplication.delayCall -= DelayedRebuild;
        UnityEditor.EditorApplication.delayCall += DelayedRebuild;
    }

    void DelayedRebuild()
    {
        if (this != null && isActiveAndEnabled) Rebuild();
    }
#endif

    [ContextMenu("Rebuild")]
    public void Rebuild()
    {
        var dome = BuildPart("Dome", domeMaterial, DomeProfile(), true);
        var wall = BuildPart("Wall", wallMaterial, WallProfile(), wallHeight > 0f);
        BuildPart("Cove", coveMaterial, CoveProfile(), buildCove && wallHeight > 0f);
        var floor = BuildPart("Floor", floorMaterial, FloorProfile(), true);
        var pool = BuildPart("Pool", poolMaterial, PoolProfile(), poolRadius > 0f && poolDepth > 0f);

        // The floor mesh has a hole where the pool is, so the pool needs its own collider.
        SetCollider(floor, floorCollider);
        SetCollider(pool, floorCollider);
        SetCollider(wall, wallCollider);
        SetCollider(dome, domeCollider);

        // The visible shell is unlit and can't cast shadows, so an invisible copy does it.
        SetShadowProxy(dome, sunShadowProxy);
        SetShadowProxy(wall, sunShadowProxy);
    }

    void SetShadowProxy(MeshFilter part, bool wanted)
    {
        if (part == null) return;
        Transform t = part.transform.Find("ShadowProxy");
        if (!wanted || shadowProxyMaterial == null)
        {
            if (t != null)
            {
                if (Application.isPlaying) Destroy(t.gameObject); else DestroyImmediate(t.gameObject);
            }
            return;
        }

        if (t == null)
        {
            var go = new GameObject("ShadowProxy");
            go.transform.SetParent(part.transform, false);
            t = go.transform;
        }
        var mf = t.GetComponent<MeshFilter>();
        if (mf == null) mf = t.gameObject.AddComponent<MeshFilter>();
        var mr = t.GetComponent<MeshRenderer>();
        if (mr == null) mr = t.gameObject.AddComponent<MeshRenderer>();

        mf.sharedMesh = part.sharedMesh;
        mr.sharedMaterial = shadowProxyMaterial;
        // ShadowsOnly: never drawn, only rendered into the shadow map. The material's
        // Render Face = Both makes the inward-facing shell block light coming from outside.
        mr.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    void SetCollider(MeshFilter part, bool wanted)
    {
        if (part == null) return;
        var col = part.GetComponent<MeshCollider>();
        if (wanted)
        {
            if (col == null) col = part.gameObject.AddComponent<MeshCollider>();
            col.sharedMesh = null; // force refresh after the mesh changed
            col.sharedMesh = part.sharedMesh;
        }
        else if (col != null)
        {
            if (Application.isPlaying) Destroy(col); else DestroyImmediate(col);
        }
    }

    // ---------- Profiles (ordered so the shared winding faces the viewer) ----------

    ProfilePoint[] DomeProfile()
    {
        float thetaO = OculusTheta;
        var p = new ProfilePoint[domeRings + 1];
        for (int i = 0; i <= domeRings; i++)
        {
            float t = i / (float)domeRings;                       // 0 at springline, 1 at oculus
            float theta = Mathf.Lerp(Mathf.PI * 0.5f, thetaO, t); // polar angle from vertical
            float s = Mathf.Sin(theta), c = Mathf.Cos(theta);
            // Inward normal of an ellipsoid (radius, domeHeight): negative gradient.
            p[i] = new ProfilePoint(radius * s, wallHeight + domeHeight * c,
                                    -s / radius, -c / domeHeight, t);
        }
        return p;
    }

    ProfilePoint[] WallProfile()
    {
        var p = new ProfilePoint[wallRings + 1];
        for (int i = 0; i <= wallRings; i++)
        {
            float t = i / (float)wallRings;
            p[i] = new ProfilePoint(radius, t * wallHeight, -1f, 0f, t);
        }
        return p;
    }

    ProfilePoint[] CoveProfile()
    {
        float r = radius - coveInset;
        float y0 = Mathf.Max(0f, wallHeight - coveHeight);
        return new[]
        {
            new ProfilePoint(r, y0, -1f, 0f, 0f),
            new ProfilePoint(r, wallHeight, -1f, 0f, 1f),
        };
    }

    ProfilePoint[] FloorProfile()
    {
        float inner = (poolRadius > 0f && poolDepth > 0f) ? Mathf.Min(poolRadius, radius * 0.95f) : 0f;
        var p = new ProfilePoint[floorRings + 1];
        for (int i = 0; i <= floorRings; i++)
        {
            float r = Mathf.Lerp(inner, radius, i / (float)floorRings);
            p[i] = new ProfilePoint(r, 0f, 0f, 1f, r / radius);
        }
        return p;
    }

    ProfilePoint[] PoolProfile()
    {
        float pr = Mathf.Min(poolRadius, radius * 0.95f);
        float d = -poolDepth;
        // Bed (centre -> edge, facing up), then rim (bottom -> top, facing the centre).
        // The duplicated corner gives a hard edge; the strip between is zero-area.
        return new[]
        {
            new ProfilePoint(0f, d, 0f, 1f, 0f),
            new ProfilePoint(pr, d, 0f, 1f, pr / radius),
            new ProfilePoint(pr, d, -1f, 0f, pr / radius),
            new ProfilePoint(pr, 0f, -1f, 0f, pr / radius),
        };
    }

    // ---------- Mesh building ----------

    MeshFilter BuildPart(string partName, Material mat, ProfilePoint[] profile, bool active)
    {
        Transform t = transform.Find(partName);
        if (t == null)
        {
            var go = new GameObject(partName);
            go.transform.SetParent(transform, false);
            t = go.transform;
        }
        t.gameObject.SetActive(active);
        if (!active) return null;

        var mf = t.GetComponent<MeshFilter>();
        if (mf == null) mf = t.gameObject.AddComponent<MeshFilter>();
        var mr = t.GetComponent<MeshRenderer>();
        if (mr == null) mr = t.gameObject.AddComponent<MeshRenderer>();

        // Everything here is emissive/unlit, so skip shadow and probe work (matters on Quest).
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        // Only assign materials in the editor. In Play mode other scripts (like the
        // colour changer) may have swapped in their own material copy; don't undo that.
        if (mat != null && !Application.isPlaying) mr.sharedMaterial = mat;

        // Meshes are regenerated on enable, so don't serialise them into the scene.
        if (mf.sharedMesh == null)
            mf.sharedMesh = new Mesh { name = $"Skyspace_{partName}", hideFlags = HideFlags.DontSave };

        Revolve(profile, mf.sharedMesh);
        return mf;
    }

    void Revolve(ProfilePoint[] profile, Mesh mesh)
    {
        int cols = radialSegments + 1; // duplicate seam column for clean UVs
        int rows = profile.Length;
        var verts = new Vector3[cols * rows];
        var norms = new Vector3[cols * rows];
        var uvs = new Vector2[cols * rows];

        for (int r = 0; r < rows; r++)
        {
            ProfilePoint p = profile[r];
            Vector2 n2 = new Vector2(p.nr, p.ny).normalized;
            for (int i = 0; i < cols; i++)
            {
                float u = i / (float)radialSegments;
                float phi = u * Mathf.PI * 2f;
                float cx = Mathf.Cos(phi), sz = Mathf.Sin(phi);
                int k = r * cols + i;
                verts[k] = new Vector3(p.r * cx, p.y, p.r * sz);
                norms[k] = new Vector3(n2.x * cx, n2.y, n2.x * sz);
                uvs[k] = new Vector2(u, p.v);
            }
        }

        var tris = new int[(rows - 1) * radialSegments * 6];
        int t = 0;
        for (int r = 0; r < rows - 1; r++)
        {
            for (int i = 0; i < radialSegments; i++)
            {
                int a = r * cols + i, b = a + 1, c = a + cols, d = c + 1;
                tris[t++] = d; tris[t++] = c; tris[t++] = a;
                tris[t++] = d; tris[t++] = a; tris[t++] = b;
            }
        }

        mesh.Clear();
        mesh.indexFormat = verts.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.vertices = verts;
        mesh.normals = norms;
        mesh.uv = uvs;
        mesh.triangles = tris;
        mesh.RecalculateBounds();
    }

#if UNITY_EDITOR
    void OnDrawGizmosSelected()
    {
        // Oculus ring, so you can see the target height while placing the climbing structure.
        Gizmos.color = Color.cyan;
        Gizmos.matrix = transform.localToWorldMatrix;
        float y = OculusHeight;
        const int n = 64;
        for (int i = 0; i < n; i++)
        {
            float a0 = i / (float)n * Mathf.PI * 2f, a1 = (i + 1) / (float)n * Mathf.PI * 2f;
            Gizmos.DrawLine(new Vector3(Mathf.Cos(a0) * oculusRadius, y, Mathf.Sin(a0) * oculusRadius),
                            new Vector3(Mathf.Cos(a1) * oculusRadius, y, Mathf.Sin(a1) * oculusRadius));
        }
    }
#endif
}