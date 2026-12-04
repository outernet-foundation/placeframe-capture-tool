using UnityEngine;
using UnityEngine.UI;

namespace Placeframe.Client
{
    [RequireComponent(typeof(RectTransform))]
    [ExecuteAlways]
    public class ColumnsLayoutGroup : MonoBehaviour, ILayoutElement, ILayoutGroup
    {
        private RectTransform _rectTransform;
        private float _spacing;

        public int layoutPriority => 1;

        public float minWidth => -1f;
        public float minHeight => TallestChildPreferredHeight();
        public float preferredWidth => -1f;
        public float preferredHeight => TallestChildPreferredHeight();
        public float flexibleWidth => -1f;
        public float flexibleHeight => -1f;

        public float spacing
        {
            get => _spacing;
            set
            {
                _spacing = value;
                Relayout();
                MarkSelfForRebuild();
            }
        }

        public void CalculateLayoutInputHorizontal() { }

        public void CalculateLayoutInputVertical() { }

        public void SetLayoutHorizontal() => Relayout();

        public void SetLayoutVertical() => Relayout();

        private void Awake() => _rectTransform = (RectTransform)transform;

        private void OnEnable() => MarkSelfForRebuild();

        private void OnDisable() => MarkSelfForRebuild();

        private void OnRectTransformDimensionsChange() => MarkSelfForRebuild();

        private void OnTransformChildrenChanged()
        {
            Relayout();
            MarkSelfForRebuild();
        }

        private void Relayout()
        {
            var step = 1f / _rectTransform.childCount;

            for (var index = 0; index < _rectTransform.childCount; index++)
            {
                if (_rectTransform.GetChild(index) is not RectTransform child)
                    continue;

                child.anchorMin = new Vector2(step * index, 0f);
                child.anchorMax = new Vector2(step * (index + 1), 1f);
                child.offsetMin = new Vector2(Mathf.Lerp(0f, _spacing, index * step), 0f);
                child.offsetMax = new Vector2(Mathf.Lerp(-_spacing, 0f, (index + 1) * step), 0f);
            }
        }

        private float TallestChildPreferredHeight()
        {
            var tallest = 0f;

            for (var index = 0; index < _rectTransform.childCount; index++)
            {
                if (_rectTransform.GetChild(index) is not RectTransform child)
                    continue;
                if (!child.gameObject.activeInHierarchy)
                    continue;

                tallest = Mathf.Max(tallest, LayoutUtility.GetPreferredHeight(child));
            }

            return tallest;
        }

        private void MarkSelfForRebuild() => LayoutRebuilder.MarkLayoutForRebuild(_rectTransform);
    }
}
