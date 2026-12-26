using HarmonyLib;
using UnityEngine;

namespace Potato;

// Unity keeps drawing the native rows. Their render queues give them the place around the batch that stock gives them among the
// images of their depth, so other rows of the depth can join the batch.
internal sealed partial class DecoStore
{
    private static readonly AccessTools.FieldRef<scrVisualDecoration, Material> imageMaterial =
        AccessTools.FieldRefAccess<scrVisualDecoration, Material>("meshRendererMat");
    private Material textMaterial;

    private void OrderNatives()
    {
        bool legacy = ADOBase.controller.disableV15Features, blended = false;
        for (int id = 0; id < Count; id++) blended |= states[id].Native is null && states[id].Blend != DecorationBlendMode.None;
        // Of all rows with the same depth stock draws the particles first, before it copies the screen for blended images. The batch
        // copies at queue 2999 for an old chart.
        if (legacy || layered != null) OrderParticles(legacy ? 2998 : FirstLayer);
        // Stock draws text last. The batch draws blended images at 3001.
        if (blended) OrderText(textMaterial = new Material(Canvas.GetDefaultCanvasMaterial()) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3002 });
        for (int id = 0; id < Count; id++) Place(id, Queue(id));
    }

    private void ResetNatives()
    {
        OrderParticles(3000);
        for (int id = 0; id < Count; id++) Place(id, 3000);
        if (textMaterial is null) return;
        OrderText(null);
        Object.Destroy(textMaterial);
        textMaterial = null;
    }

    private void Place(int id, int queue)
    {
        if (layers == null || layers[id] == 0 || states[id].Native is not scrVisualDecoration image) return;
        // Unity draws a copy from the first time that the game reads the material of the renderer.
        var own = imageMaterial(image);
        var drawn = image.meshRenderer.sharedMaterial;
        if (own) own.renderQueue = queue;
        if (own && drawn) drawn.renderQueue = queue;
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
