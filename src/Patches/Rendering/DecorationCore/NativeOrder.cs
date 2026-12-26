using HarmonyLib;
using UnityEngine;

namespace Potato;

// Unity keeps drawing the native rows. Their render queues give them the place around the batch that stock gives them among the
// images of their depth, so other rows of the depth can join the batch. A V15 image without a blend mode also loses its screen copy.
internal sealed partial class DecoStore
{
    private static readonly AccessTools.FieldRef<scrVisualDecoration, Material> imageMaterial =
        AccessTools.FieldRefAccess<scrVisualDecoration, Material>("meshRendererMat");
    private Material textMaterial;
    private Shader imageShader;

    private void OrderNatives()
    {
        bool legacy = ADOBase.controller.disableV15Features, blended = false;
        for (int id = 0; id < Count; id++) blended |= states[id].Native is null && states[id].Blend != DecorationBlendMode.None;
        // Of all rows with the same depth stock draws the particles first, before it copies the screen for blended images. The batch
        // copies at queue 2999 for an old chart and at FirstLayer for a V15 chart.
        if (legacy || layered != null) OrderParticles(legacy ? 2998 : FirstLayer - 1);
        // Stock draws text last. The batch draws the blended images of an old chart at 3001.
        if (blended && legacy) OrderText(textMaterial = new Material(Canvas.GetDefaultCanvasMaterial()) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3002 });
        imageShader = layered == null ? null : DecoBatch.ImageShader;
        for (int id = 0; id < Count; id++) Place(id);
    }

    private void ResetNatives()
    {
        OrderParticles(3000);
        for (int id = 0; id < Count; id++) Place(id, 3000, scrDecorationManager.visualDecoShader);
        imageShader = null;
        if (textMaterial is null) return;
        OrderText(null);
        Object.Destroy(textMaterial);
        textMaterial = null;
    }

    private void Place(int id) => Place(id, Queue(id), imageShader is null || Copies(id) ? scrDecorationManager.visualDecoShader : imageShader);

    private void Place(int id, int queue, Shader shader)
    {
        if (layered?[id] != true || states[id].Native is not scrVisualDecoration image) return;
        // Unity draws a copy from the first time that the game reads the material of the renderer.
        var own = imageMaterial(image);
        if (!own) return;
        Set(own);
        var drawn = image.meshRenderer.sharedMaterial;
        if (drawn) Set(drawn);

        void Set(Material material)
        {
            if (!DecoBatch.DrawsImage(material.shader)) return;
            if (material.shader != shader) material.shader = shader;
            material.renderQueue = queue;
        }
    }

    private void OrderParticles(int queue)
    {
        for (int id = 0; id < Count; id++)
            if (states[id].Native is scrParticleDecoration { particleSystem: { } system } && system)
                system.GetComponent<ParticleSystemRenderer>().material.renderQueue = queue;
    }

    private void OrderText(Material material)
    {
        for (int id = 0; id < Count; id++)
            if (states[id].Native is scrTextDecoration { text: { } text } && text) text.material = material;
    }
}
