// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
#if CREATOR
using Polytoria.Datamodel.Creator;
#endif
using Polytoria.Datamodel.Data;
using Polytoria.Scripting;
using Polytoria.Scripting.Datatypes;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Polytoria.Datamodel.Services;

[Static("ScriptService")]
public sealed partial class ScriptService : Instance
{
	private const DynamicallyAccessedMemberTypes DynamicallyAccessedTypes = DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods;
	private const BindingFlags ScriptMemberFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

	private static readonly Dictionary<(Type, bool), MemberTable> _memberTables = [];
	private static readonly Dictionary<Type, (MethodInfo, ScriptMetamethodAttribute)[]> _metaMethodCache = [];

	// Dictionary of all data type exposed to scripting
	public static readonly Dictionary<string, Type> GlobalDataMap = new()
	{
		{ "Vector3", typeof(PTVector3) },
		{ "Vector2", typeof(PTVector2) },
		{ "Quaternion", typeof(PTQuaternion) },
		{ "Color", typeof(PTColor) },
		{ "Variant", typeof(PTVariant) },
		{ "Bounds", typeof(PTBounds) },
		{ "NetMessage", typeof(NetMessage) },
		{ "HttpRequestData", typeof(HttpRequestData) },
		{ "HttpResponseData", typeof(HttpResponseData) },
		{ "NewServerRequestData", typeof(NewServerRequestData) },
		{ "InputButton", typeof(InputButton) },
		{ "ColorSeries", typeof(ColorSeries) },
		{ "NumberSeries", typeof(NumberSeries) },
		{ "NumberRange", typeof(NumberRange) },
		{ "UIScale", typeof(UIScale) },
		{ "ShadowLayer", typeof(ShadowLayer) },
	};

	// Dictionary of all enum exposed to scripting (populated by source generator)
	public static readonly Dictionary<string, Type> EnumMap = new(ScriptEnumMapInitializer.EnumMap);

	private readonly Dictionary<ScriptLanguagesEnum, IScriptLanguageProvider> _languageProviders = [];

	public LogDispatcher Logger { get; private set; } = null!;

	public ScriptService()
	{
		if (Globals.UseNodes)
		{
			// Only allow node creation here, scripting will be disabled in non node env (eg. unit tests)
			RegisterLanguageProvider(ScriptLanguagesEnum.Luau, new LuauProvider());
		}
	}

	public override void Init()
	{
		Logger = new()
		{
			Name = "LogDispatch",
			Root = Root
		};
		Logger.InitEntry();
		Logger.SetNetworkParent(this);
		base.Init();
	}

	public override void PreDelete()
	{
		foreach (var provider in _languageProviders.Values)
		{
			provider.Dispose();
		}
		base.PreDelete();
	}

	public void Run(Script script)
	{
		PT.Print("Running script: ", script.LuaPath);

		if (!_languageProviders.TryGetValue(script.ChosenLanguage, out var provider))
		{
			throw new Exception(script.ChosenLanguage + " is not provided");
		}

		script.LanguageProvider = provider;
		provider.Run(script);
	}

	public void CompileScript(Script script)
	{
		if (!_languageProviders.TryGetValue(script.ChosenLanguage, out var provider))
		{
			throw new Exception(script.ChosenLanguage + " is not provided");
		}

		if (string.IsNullOrWhiteSpace(script.Source)) return;

		script.Bytecode = provider.CompileSource(script.Source);
	}

	public static void Close(Script script)
	{
		PT.Print("Closing script: ", script.LuaPath);

		script.LanguageProvider.Close(script);
	}

	/// <summary>
	/// Check if any script still has a reference to an object. Can stay true until the next garbage collection of the script language
	/// </summary>
	internal bool IsReferenced(NetworkedObject obj)
	{
		return _languageProviders.Values.Any(provider => provider.IsReferenced(obj));
	}

	private void RegisterLanguageProvider(ScriptLanguagesEnum lang, IScriptLanguageProvider provider)
	{
		_languageProviders.Add(lang, provider);
	}

	public static Dictionary<string, IScriptObject?> GetStaticObjects(World root, Script? script = null)
	{
		Dictionary<string, IScriptObject?> dir = new()
		{
			{ "Environment", root.Environment },
			{ "Lighting", root.Lighting },
			{ "Players", root.Players },
			{ "ScriptService", root.ScriptService },
			{ "Hidden", root.Hidden },
			{ "ServerHidden", root.ServerHidden },
			{ "PlayerDefaults", root.PlayerDefaults },
			{ "PlayerGUI", root.PlayerGUI },
			{ "Chat", root.Chat },
			{ "Filter", root.Filter },
			{ "Camera", root.Environment.CurrentCamera },
			{ "Assets", root.Assets },
			{ "Input", root.Input },
			{ "Achievements", root.Achievements },
			{ "Tween", root.Tween },
			{ "CoreUI", root.CoreUI },
			{ "Stats", root.Stats },
			{ "Teams", root.Teams },
			{ "Datastore", root.Datastore },
			{ "Http", root.Http },
			{ "Insert", root.Insert },
			{ "Purchases", root.Purchases },
			{ "Capture", root.Capture },
			{ "Presence", root.Presence },
			{ "Preferences", root.Preferences },
			{ "Worlds", root.Worlds },
			{ "Hooks", root.Hooks }
		};

		if (script != null)
		{
#if CREATOR
			if (script.PermissionFlags.HasFlag(ScriptPermissionFlags.CreatorAccess))
			{
				dir.Add("Creator", CreatorService.Singleton);
			}
#endif
			if (script.PermissionFlags.HasFlag(ScriptPermissionFlags.IORead | ScriptPermissionFlags.IOWrite))
			{
				dir.Add("IO", root.IO);
			}
#if CREATOR
			if (script.PermissionFlags.HasFlag(ScriptPermissionFlags.ContextAccess))
			{
				dir.Add("Context", root.CreatorContext);
				dir.Add("Addons", root.CreatorContext.Addons);
				dir.Add("Selections", root.CreatorContext.Selections);
				dir.Add("History", root.CreatorContext.History);
				dir.Add("CreatorGUI", root.CreatorContext.GUIOverlay);
				dir["Camera"] = root.CreatorContext.Freelook;
			}
#endif
		}

		return dir;
	}


#pragma warning disable IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
	internal static PropertyInfo? GetScriptPropertyOfName(
#pragma warning restore IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
		[DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type,
		string name,
		bool compat = false)
	{
		return GetMemberTable(type, compat).Properties.GetValueOrDefault(name);
	}

	public static void FreePTCallback(PTCallback action)
	{
		action.LangProvider?.FreePTCallback(action);
	}

#pragma warning disable IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
	internal static (MethodInfo Method, ScriptMetamethodAttribute Attribute)[] GetMetamethods(
#pragma warning restore IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
			[DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type)
	{
		// Try to get from cache first
		if (_metaMethodCache.TryGetValue(type, out (MethodInfo, ScriptMetamethodAttribute)[]? cached))
			return cached;

		// Most types only inherit them
		(MethodInfo, ScriptMetamethodAttribute)[] metamethods = type.BaseType != null && !ScriptInterfaceInvokers.DeclaresMetamethods(type)
			? GetMetamethods(type.BaseType)
			: [.. type
				.GetMethods(ScriptMemberFlags)
				.Select(m => (Method: m, Attribute: m.GetCustomAttribute<ScriptMetamethodAttribute>(true)!))
				.Where(t => t.Attribute != null)];

		_metaMethodCache.TryAdd(type, metamethods);

		return metamethods;
	}


	internal static bool IsObjectConvertible(object? arg, Type targetType)
	{
		bool dependsOnValue = false;
		return IsObjectConvertible(arg, targetType, ref dependsOnValue);
	}

	/// <param name="dependsOnValue">Set to true if the result may differ for another value of the same type</param>
	internal static bool IsObjectConvertible(object? arg, Type targetType, ref bool dependsOnValue)
	{
		if (targetType == typeof(object)) return true;
		if (arg == null) return !targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null;

		Type argType = arg.GetType();
		if (argType == targetType) return true;
		if (targetType.IsAssignableFrom(argType)) return true;

		// unwrap Nullable and check the inner type
		Type underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;

		// double to string
		if (targetType == typeof(string) && arg is IConvertible)
			return true;

		// Enum, any integer-ish value works
		if (underlying.IsEnum)
			return arg is int or long or short or byte or double;

		// Numeric widening from double
		if (arg is double)
			return underlying == typeof(float)
				|| underlying == typeof(int)
				|| underlying == typeof(long)
				|| underlying == typeof(uint)
				|| underlying == typeof(short);

		// Whether a table fits depends on its contents
		if (arg is Array or IDictionary)
			dependsOnValue = true;

		// Array target, check element type compatibility
		if (targetType.IsArray && arg is object[] objArr)
		{
			Type? elemType = targetType.GetElementType();
			if (elemType == null) return false;
			return objArr.All((element) => IsObjectConvertible(element, elemType));
		}

		// Empty array to dictionary
		if (arg is Array { Length: 0 } && typeof(IDictionary).IsAssignableFrom(targetType))
			return true;

		// Empty dictionary to array
		if (arg is IDictionary { Count: 0 } && targetType.IsArray)
			return true;

		// Dictionary to dictionary
		if (arg is IDictionary srcDict && typeof(IDictionary).IsAssignableFrom(targetType))
		{
			if (!targetType.IsGenericType) return true;
			Type[] ga = targetType.GetGenericArguments();
			if (ga.Length != 2) return true;
			Type keyType = ga[0], valType = ga[1];
			foreach (DictionaryEntry entry in srcDict)
			{
				if (!IsObjectConvertible(entry.Key, keyType) || !IsObjectConvertible(entry.Value, valType))
					return false;
			}
			return true;
		}

		// string to double
		if (arg is string s && (underlying == typeof(int) || underlying == typeof(long)
			|| underlying == typeof(short) || underlying == typeof(float) || underlying == typeof(double)))
		{
			dependsOnValue = true;
			return double.TryParse(s, out _);
		}

		// IConvertible fallback
		if (arg is IConvertible && typeof(IConvertible).IsAssignableFrom(underlying))
			return true;

		return false;
	}

	internal static object? ConvertToPropertyType(object? value, Type targetType)
	{
		if (value == null)
			return null;

		Type underlayingType = Nullable.GetUnderlyingType(targetType) ?? targetType;

		// Handle common numeric conversions first, every number from Luau is a double
		if (value is double doubleValue)
		{
			if (underlayingType == typeof(float))
				return (float)doubleValue;
			if (underlayingType == typeof(int))
				return (int)doubleValue;
			if (underlayingType == typeof(long))
				return (long)doubleValue;
			if (underlayingType == typeof(uint))
				return (uint)doubleValue;
			if (underlayingType == typeof(short))
				return (short)doubleValue;
		}

		// If types already match, return as-is
		if (targetType.IsInstanceOfType(value))
			return value;

		// If targetType is a dictionary and value is an empty array, create an empty dictionary instance
		if (value is Array arr && arr.Length == 0)
		{
			if (typeof(IDictionary).IsAssignableFrom(targetType))
			{
				return CreateInstanceForType(targetType);
			}

			if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Dictionary<,>))
			{
				return CreateInstanceForType(targetType);
			}
		}

		// If targetType is an array and value is an empty dictionary, create an empty array instance
		if (value is IDictionary emptyDict && emptyDict.Count == 0 && targetType.IsArray)
		{
			Type? targetElementType = targetType.GetElementType();
			if (targetElementType != null)
				return ConvertListToArray([], targetElementType);
		}

		// Both Dictionary, try convert
		if (value is IDictionary sourceDict && typeof(IDictionary).IsAssignableFrom(targetType))
		{
			Type? targetKeyType = null;
			Type? targetValueType = null;

			if (targetType.IsGenericType)
			{
				Type[] genericArgs = targetType.GetGenericArguments();
				if (genericArgs.Length == 2)
				{
					targetKeyType = genericArgs[0];
					targetValueType = genericArgs[1];
				}
			}

			if (CreateInstanceForType(targetType) is not IDictionary targetDict)
				return null;

			// Convert and copy each key-value pair
			foreach (DictionaryEntry entry in sourceDict)
			{
				object? convertedKey = entry.Key;
				object? convertedValue = entry.Value;

				// Convert key if target key type is known
				if (targetKeyType != null && entry.Key != null)
				{
					convertedKey = ConvertToPropertyType(entry.Key, targetKeyType);
				}

				// Convert value if target value type is known
				if (targetValueType != null && entry.Value != null)
				{
					convertedValue = ConvertToPropertyType(entry.Value, targetValueType);
				}

				if (convertedKey != null)
				{
					targetDict[convertedKey] = convertedValue;
				}
			}

			return targetDict;
		}

		// Handle object[] with uniform types
		if (value is object[] objectArray && objectArray.Length > 0 && targetType.IsArray)
		{
			Type? targetElementType = targetType.GetElementType();
			if (targetElementType == null)
				return null;

			// If all elements are compatible, create a typed array
			if (objectArray.All((element) => IsObjectConvertible(element, targetElementType)))
			{
				List<object> convertedList = [];
				for (int i = 0; i < objectArray.Length; i++)
				{
					object? convertedElement = ConvertToPropertyType(objectArray[i], targetElementType);
					if (convertedElement != null)
					{
						convertedList.Add(convertedElement);
					}
				}
				return ConvertListToArray(convertedList, targetElementType);
			}
		}

		if (targetType.IsEnum)
		{
			return Enum.ToObject(targetType, Convert.ToInt32(value));
		}

		try
		{
			return Convert.ChangeType(value, underlayingType);
		}
		catch
		{
			if (Globals.IsBetaBuild)
			{
				throw new Exception("Property type is invalid, tried to convert " + value.GetType().Name + " to " + targetType.Name);
			}
			else
			{
				throw new Exception("Property type is invalid");
			}
		}
	}

	internal static bool IsAsyncMethod(MethodInfo method)
	{
		if (method.ReturnType == typeof(Task)) return true;
		Type attType = typeof(AsyncStateMachineAttribute);

		// Obtain the custom attribute for the method.
		// The value returned contains the StateMachineType property.
		// Null is returned if the attribute isn't present for the method.
		AsyncStateMachineAttribute? attrib = (AsyncStateMachineAttribute?)method.GetCustomAttribute(attType);

		return attrib != null;
	}

#pragma warning disable IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
	internal static MethodsCacheData ResolveMethods([DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type, string key, bool compatibility)
#pragma warning restore IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
	{
		return GetMemberTable(type, compatibility).Methods.GetValueOrDefault(key, MethodsCacheData.None);
	}

#pragma warning disable IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
	private static MemberTable GetMemberTable([DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type, bool compatibility)
#pragma warning restore IL2114 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which has 'DynamicallyAccessedMembersAttribute' requirements.
	{
		if (_memberTables.TryGetValue((type, compatibility), out MemberTable? table))
			return table;

		table = new(
			CollectProperties(type.GetProperties(ScriptMemberFlags), compatibility),
			CollectMethods(type.GetMethods(ScriptMemberFlags), compatibility));
		_memberTables[(type, compatibility)] = table;

		return table;
	}

	private static Dictionary<string, PropertyInfo> CollectProperties(PropertyInfo[] properties, bool compatibility)
	{
		Dictionary<string, PropertyInfo> result = new(GetNameComparer(compatibility));

		if (compatibility)
		{
			// Legacy names win over the regular ones
			foreach (PropertyInfo property in properties)
			{
				if (property.GetCustomAttribute<ScriptLegacyPropertyAttribute>() is { } legacy)
					result.TryAdd(legacy.PropertyName, property);
			}
		}

		foreach (PropertyInfo property in properties)
		{
			if (property.IsDefined(typeof(ScriptPropertyAttribute), false))
				result.TryAdd(property.Name, property);
		}

		return result;
	}

	private static Dictionary<string, MethodsCacheData> CollectMethods(MethodInfo[] methods, bool compatibility)
	{
		StringComparer comparer = GetNameComparer(compatibility);
		Dictionary<string, List<AttributedMethod>> regular = new(comparer);
		Dictionary<string, List<AttributedMethod>> legacy = new(comparer);

		foreach (MethodInfo info in methods)
		{
			AttributedMethod method = new(info, info.GetCustomAttribute<ScriptMethodAttribute>(), info.GetCustomAttribute<ScriptLegacyMethodAttribute>());

			if (method.Attribute != null)
			{
				AddOverload(regular, info.Name, method);
				if (method.Attribute.MethodName is { } name && !comparer.Equals(name, info.Name))
					AddOverload(regular, name, method);
			}

			if (compatibility && method.LegacyAttribute?.MethodName is { } legacyName)
				AddOverload(legacy, legacyName, method);
		}

		Dictionary<string, MethodsCacheData> result = new(comparer);

		// A legacy name hides the regular methods of the same name
		foreach ((string name, List<AttributedMethod> overloads) in legacy.Concat(regular))
		{
			result.TryAdd(name, new()
			{
				Methods = [.. overloads.Select(m => m.Info)],
				ConvertParamsToGD = overloads.Any(m => m.Attribute?.ConvertParamsToGD == true || m.LegacyAttribute?.ConvertParamsToGD == true),
				GetParamsAsFunction = overloads.Any(m => m.Attribute?.GetParamsAsFunction == true),
				SemiStatic = overloads.Any(m => m.Attribute?.SemiStatic == true),
			});
		}

		return result;
	}

	private static void AddOverload(Dictionary<string, List<AttributedMethod>> methods, string name, AttributedMethod method)
	{
		if (!methods.TryGetValue(name, out List<AttributedMethod>? overloads))
			methods[name] = overloads = [];

		overloads.Add(method);
	}

	private static StringComparer GetNameComparer(bool compatibility) => compatibility ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	// --------------- HANDLE INSTANCE FOR TYPES ---------------
	internal static object CreateInstanceForType(Type targetType)
	{
		// Instance types
		if (targetType == typeof(Instance))
			return new Instance();
		if (targetType == typeof(Physical))
			return new Physical();
		if (targetType == typeof(Dynamic))
			return new Dynamic();
		if (targetType == typeof(Environment.RayResult))
			return new Environment.RayResult();

		// Data types
		if (targetType == typeof(HttpResponseData))
			return new HttpResponseData();

		// Primitive types
		if (targetType == typeof(int))
			return 0;
		if (targetType == typeof(string))
			return string.Empty;

		// Dictionary types
		else if (targetType == typeof(Dictionary<string, int>))
			return new Dictionary<string, int>();
		else if (targetType == typeof(Dictionary<string, string>))
			return new Dictionary<string, string>();
		else if (targetType == typeof(Dictionary<string, object>))
			return new Dictionary<string, object>();
		else if (targetType == typeof(Dictionary<object, object>))
			return new Dictionary<object, object>();
		else if (targetType == typeof(Dictionary<int, string>))
			return new Dictionary<int, string>();

		throw new NotSupportedException($"INTERNAL BUG: CreateInstanceForType: Type {targetType} is not supported in AOT");
	}

	internal static object ConvertListToArray(List<object> list, Type elementType)
	{
		// Handle specific types explicitly for AOT compatibility
		if (elementType == typeof(int))
		{
			return list.Cast<int>().ToArray();
		}
		else if (elementType == typeof(string))
		{
			return list.Cast<string>().ToArray();
		}
		else if (elementType == typeof(double))
		{
			return list.Cast<double>().ToArray();
		}
		else if (elementType == typeof(float))
		{
			return list.Cast<float>().ToArray();
		}
		else if (elementType == typeof(bool))
		{
			return list.Cast<bool>().ToArray();
		}
		else if (elementType == typeof(long))
		{
			return list.Cast<long>().ToArray();
		}
		else if (elementType == typeof(uint))
		{
			return list.Cast<uint>().ToArray();
		}
		else if (elementType == typeof(object))
		{
			return list.ToArray();
		}

		// Instance types
		else if (elementType == typeof(NetworkedObject))
		{
			return list.Cast<NetworkedObject>().ToArray();
		}
		else if (elementType == typeof(Instance))
		{
			return list.Cast<Instance>().ToArray();
		}
		else if (elementType == typeof(Physical))
		{
			return list.Cast<Physical>().ToArray();
		}
		else if (elementType == typeof(Dynamic))
		{
			return list.Cast<Dynamic>().ToArray();
		}
		else if (elementType == typeof(Player))
		{
			return list.Cast<Player>().ToArray();
		}
#if CREATOR
		else if (elementType == typeof(CreatorAddons.AddonPermissionEnum))
		{
			return list.Cast<CreatorAddons.AddonPermissionEnum>().ToArray();
		}
#endif
		else if (elementType == typeof(ShadowLayer))
		{
			ShadowLayer[] arr = new ShadowLayer[list.Count];
			for (int i = 0; i < list.Count; i++)
				arr[i] = (ShadowLayer)list[i];
			return arr;
		}

		throw new NotSupportedException($"INTERNAL BUG: ConvertListToArray: Array element type {elementType} is not supported in AOT");
	}

	public struct MethodsCacheData
	{
		internal static readonly MethodsCacheData None = new() { Methods = [] };

		public MethodInfo[] Methods;
		public bool ConvertParamsToGD;
		public bool GetParamsAsFunction;
		public bool SemiStatic;
	}

	private sealed record MemberTable(Dictionary<string, PropertyInfo> Properties, Dictionary<string, MethodsCacheData> Methods);

	private readonly record struct AttributedMethod(MethodInfo Info, ScriptMethodAttribute? Attribute, ScriptLegacyMethodAttribute? LegacyAttribute);
}
