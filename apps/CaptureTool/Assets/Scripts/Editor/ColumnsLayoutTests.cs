using NUnit.Framework;

using UnityEditor;

using UnityEngine;
using UnityEngine.UI;

using TMPro;

using Nessle;

using static Nessle.UIBuilder;

namespace Placeframe.Client
{
    public class ColumnsLayoutTests
    {
        private const float ButtonVerticalPadding = 14f;

        [Test]
        public void ColumnsRowGrowsToFitWrappedLabels()
        {
            UIBuilder.primitives = AssetDatabase.LoadAssetAtPath<UIPrimitiveSet>("Assets/UI Primitives/UIPrimitiveSet.asset");

            foreach (var rowWidth in new[] { 500f, 605f, 665f, 725f, 860f, 960f, 1000f })
            {
                var row = BuildRow(rowWidth, "Pause", "Cancel Reconstruction");
                try
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(row.rectTransform);

                    var columnsRect = (RectTransform)row.rectTransform.GetChild(0);
                    var wrappedButton = (RectTransform)columnsRect.GetChild(1);
                    var wrappedText = wrappedButton.GetComponentInChildren<TMP_Text>();

                    Assert.Greater(
                        columnsRect.rect.height,
                        110f,
                        $"rowWidth={rowWidth} height={columnsRect.rect.height}");
                    Assert.AreEqual(
                        LayoutUtility.GetPreferredHeight(wrappedButton),
                        columnsRect.rect.height,
                        0.5f,
                        $"rowWidth={rowWidth} height={columnsRect.rect.height}");
                    Assert.GreaterOrEqual(
                        LayoutUtility.GetPreferredHeight(wrappedButton),
                        wrappedText.preferredHeight + 2f * ButtonVerticalPadding,
                        $"rowWidth={rowWidth} textHeight={wrappedText.preferredHeight}");
                    Assert.AreEqual(
                        VerticalAlignmentOptions.Middle,
                        wrappedText.verticalAlignment);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(row.gameObject);
                }
            }
        }

        [Test]
        public void ColumnsRowStaysAtMinimumHeightForSingleLineLabels()
        {
            UIBuilder.primitives = AssetDatabase.LoadAssetAtPath<UIPrimitiveSet>("Assets/UI Primitives/UIPrimitiveSet.asset");

            var row = BuildRow(960f, "Pause");
            try
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(row.rectTransform);

                var columnsRect = (RectTransform)row.rectTransform.GetChild(0);

                Assert.AreEqual(75f, columnsRect.rect.height, 0.5f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(row.gameObject);
            }
        }

        private static IControl BuildRow(float rowWidth, params string[] labels)
        {
            var buttons = new IControl[labels.Length];
            for (var index = 0; index < labels.Length; index++)
                buttons[index] = UIElements.LabeledButton(
                    new UIElements.LabeledButtonProps() { label = Props.Value(labels[index]) });

            var row = VerticalLayout(new()
            {
                childControlWidth = Props.Value(true),
                childControlHeight = Props.Value(true),
                spacing = Props.Value(10f),
                padding = Props.Value(new RectOffset(30, 30, 30, 30)),
                children = Props.List(
                    UIElements.Columns(new()
                    {
                        spacing = Props.Value(30f),
                        layout = new() { flexibleWidth = Props.Value(1f), minHeight = Props.Value(75f) },
                        columns = Props.List(buttons)
                    })
                )
            });

            row.rectTransform.sizeDelta = new Vector2(rowWidth, 500f);

            return row;
        }
    }
}
