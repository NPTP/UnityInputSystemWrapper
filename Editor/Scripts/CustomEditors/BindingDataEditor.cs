using System.Collections.Generic;
using NPTP.InputSystemWrapper.Bindings;
using NPTP.InputSystemWrapper.Utilities.Collections;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.AddressableAssets;
#if ISW_LOCALIZATION
using System.Linq;
using UnityEditor.Localization;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;
#endif

namespace NPTP.InputSystemWrapper.Editor.CustomEditors
{
    /// <summary>
    /// Shows every binding in the asset expanded, one row each: the control path and its display name
    /// on the left, the sprite and a preview of it on the right.
    /// <para>
    /// There is nothing here for adding or removing entries. The set of controls belongs to the device, so
    /// it is filled in by input code generation from the input system's layout registry - what is editable
    /// is how each control is presented, not which controls exist.
    /// </para>
    /// </summary>
    [CustomEditor(typeof(BindingData))]
    internal class BindingDataEditor : UnityEditor.Editor
    {
        private const float MIN_SPRITE_SIZE = 64f;
        private const string ASSET_GUID_FIELD = "m_AssetGUID";

        /// <summary>One per entry asset, keyed by its GUID, so each is built once rather than per repaint.</summary>
        private readonly Dictionary<string, SerializedObject> entrySerializedObjects = new();

        /// <summary>
        /// The square's side, and with it the row's height. Sized to the column beside it - a control path,
        /// then a label and a field each for the localization key and the display name - so the two line up.
        /// </summary>
        private static float SpriteSize => Mathf.Max(MIN_SPRITE_SIZE,
            EditorStyles.miniLabel.lineHeight * 2 +
            EditorGUIUtility.singleLineHeight * 3 +
            EditorGUIUtility.standardVerticalSpacing * 4);
        private const float ROW_SPACING = 2f;

#if ISW_LOCALIZATION
        private readonly HashSet<Object> expandedLocalizedStrings = new();
#endif

        private SerializedProperty keyValueCombos;

        /// <summary>
        /// Unity's own search field, so this reads as the search boxes everywhere else in the editor do -
        /// magnifying glass, clear button and all - rather than a plain text field.
        /// </summary>
        private SearchField searchField;

        private string searchFilter = string.Empty;

        private GUIStyle ControlPathStyle => new(EditorStyles.boldLabel) { wordWrap = true };

        private void OnEnable()
        {
            searchField = new SearchField();

            SerializedProperty dictionary = serializedObject.FindProperty(BindingData.EDITOR_DictionaryField);
            keyValueCombos = dictionary?.FindPropertyRelative(SerializableDictionary<string, AssetReference>.EDITOR_KeyValueCombosField);
        }

        public override void OnInspectorGUI()
        {
            if (keyValueCombos == null)
            {
                EditorGUILayout.HelpBox("Could not read the binding dictionary on this asset.", MessageType.Error);
                return;
            }

            serializedObject.Update();

            DrawHeader(out int shownCount);

            for (int i = 0; i < keyValueCombos.arraySize; i++)
            {
                SerializedProperty combo = keyValueCombos.GetArrayElementAtIndex(i);
                SerializedProperty key = combo.FindPropertyRelative(KeyValueCombo<string, AssetReference>.EDITOR_KeyField);

                if (!MatchesFilter(key.stringValue))
                {
                    continue;
                }

                DrawEntry(key, combo.FindPropertyRelative(KeyValueCombo<string, AssetReference>.EDITOR_ValueField));
            }

            if (shownCount == 0)
            {
                EditorGUILayout.HelpBox(keyValueCombos.arraySize == 0
                        ? "No bindings yet. They are filled in when input code is generated, from the devices your control schemes use."
                        : "No bindings match the search.",
                    MessageType.Info);
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawHeader(out int shownCount)
        {
            shownCount = 0;
            for (int i = 0; i < keyValueCombos.arraySize; i++)
            {
                SerializedProperty key = keyValueCombos.GetArrayElementAtIndex(i)
                    .FindPropertyRelative(KeyValueCombo<string, AssetReference>.EDITOR_KeyField);
                if (MatchesFilter(key.stringValue)) shownCount++;
            }

            EditorGUILayout.Space();

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            {
                searchFilter = searchField.OnToolbarGUI(searchFilter);
                GUILayout.Label($"{shownCount} / {keyValueCombos.arraySize}", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space();
        }

        private bool MatchesFilter(string controlPath)
        {
            return string.IsNullOrEmpty(searchFilter) ||
                   (controlPath != null && controlPath.IndexOf(searchFilter, System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void DrawEntry(SerializedProperty key, SerializedProperty value)
        {
            // Each entry is its own asset now, so its fields are edited through its own SerializedObject
            // rather than as part of this one.
            SerializedObject entry = GetEntrySerializedObject(value);
            if (entry == null)
            {
                DrawMissingEntry(key);
                return;
            }

            entry.Update();
            SerializedProperty defaultDisplayName = entry.FindProperty(BindingInfo.EDITOR_DefaultDisplayNameField);
            SerializedProperty sprite = entry.FindProperty(BindingInfo.EDITOR_SpriteField);

            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);

            EditorGUILayout.BeginVertical();
            {
                // The control path identifies the entry and is owned by generation, so it is shown rather
                // than edited.
                EditorGUILayout.LabelField(key.stringValue, ControlPathStyle);

                DrawLocalization(entry);

                // Labels above the fields rather than beside them, so each gets the column's full width.
                EditorGUILayout.LabelField("Default Display Name", EditorStyles.miniLabel);
                EditorGUILayout.PropertyField(defaultDisplayName, GUIContent.none);

                GUILayout.FlexibleSpace();
            }
            EditorGUILayout.EndVertical();

            DrawSpriteField(sprite);

            EditorGUILayout.EndHorizontal();
            GUILayout.Space(ROW_SPACING);

            entry.ApplyModifiedProperties();
        }

        private void DrawLocalization(SerializedObject entry)
        {
#if ISW_LOCALIZATION
            BindingInfo bindingInfo = (BindingInfo)entry.targetObject;
            bool expanded = DrawLocalizedStringField(entry, bindingInfo);
            if (bindingInfo.EDITOR_HasLocalizedDisplayName)
            {
                if (!expanded)
                {
                    EditorGUILayout.LabelField(GetLocalizedText(bindingInfo.EDITOR_LocalizedDisplayName), EditorStyles.wordWrappedLabel);
                }

                return;
            }
#endif
            EditorGUILayout.LabelField("Localization Key", EditorStyles.miniLabel);
            EditorGUILayout.PropertyField(entry.FindProperty(BindingInfo.EDITOR_LocalizationKeyField), GUIContent.none);
        }

#if ISW_LOCALIZATION
        private bool DrawLocalizedStringField(SerializedObject entry, BindingInfo bindingInfo)
        {
            SerializedProperty localizedString = entry.FindProperty(BindingInfo.EDITOR_LocalizedDisplayNameField);
            localizedString.isExpanded = expandedLocalizedStrings.Contains(bindingInfo);
            EditorGUILayout.PropertyField(localizedString, new GUIContent("Localized String"));

            if (localizedString.isExpanded)
            {
                expandedLocalizedStrings.Add(bindingInfo);
            }
            else
            {
                expandedLocalizedStrings.Remove(bindingInfo);
            }

            return localizedString.isExpanded;
        }

        private static string GetLocalizedText(LocalizedString localizedString)
        {
            StringTableCollection collection = LocalizationEditorSettings.GetStringTableCollection(localizedString.TableReference);
            SharedTableData.SharedTableEntry sharedEntry = collection == null
                ? null
                : collection.SharedData.GetEntryFromReference(localizedString.TableEntryReference);
            if (sharedEntry == null)
            {
                return "Missing table entry";
            }

            return string.Join("    ", collection.StringTables.Select(table =>
                $"{table.LocaleIdentifier.Code}: {table.GetEntry(sharedEntry.Id)?.Value}"));
        }
#endif

        /// <summary>
        /// The entry asset an AssetReference points at, or null when it points at nothing. Kept between
        /// frames, since building one per entry per repaint would be wasteful on a device with a hundred
        /// of them.
        /// </summary>
        private SerializedObject GetEntrySerializedObject(SerializedProperty value)
        {
            string assetGuid = value.FindPropertyRelative(ASSET_GUID_FIELD).stringValue;
            if (string.IsNullOrEmpty(assetGuid))
            {
                return null;
            }

            if (entrySerializedObjects.TryGetValue(assetGuid, out SerializedObject cached) && cached.targetObject != null)
            {
                return cached;
            }

            BindingInfo bindingInfo = AssetDatabase.LoadAssetAtPath<BindingInfo>(AssetDatabase.GUIDToAssetPath(assetGuid));
            if (bindingInfo == null)
            {
                return null;
            }

            SerializedObject entry = new(bindingInfo);
            entrySerializedObjects[assetGuid] = entry;
            return entry;
        }

        private void DrawMissingEntry(SerializedProperty key)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            EditorGUILayout.LabelField(key.stringValue, ControlPathStyle);
            EditorGUILayout.LabelField("Missing entry asset. Regenerate to recreate it.", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(ROW_SPACING);
        }

        /// <summary>
        /// A large object field: a preview of the sprite inside a bordered box, keeping the same box when
        /// nothing is assigned, which is the same control Unity's own inspectors use for sprite slots.
        /// <para>
        /// It is square, and its side sets the row's height.
        /// </para>
        /// </summary>
        private static void DrawSpriteField(SerializedProperty sprite)
        {
            float size = SpriteSize;
            Rect spriteRect = GUILayoutUtility.GetRect(size, size, GUILayout.Width(size), GUILayout.Height(size));

            EditorGUI.ObjectField(spriteRect, sprite, typeof(Sprite), GUIContent.none);
        }
    }
}
