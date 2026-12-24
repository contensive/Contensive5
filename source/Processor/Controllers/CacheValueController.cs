using System;
using System.Globalization;

namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Convert a value read from cache to the type requested. Pure, no core or cache connection needed.
    /// Remote (Redis) and local file cache documents are json. Json has one integer type and one floating type,
    /// so an int is read back as a long and a decimal as a double, and a direct unboxing cast fails.
    /// </summary>
    public static class CacheValueController {
        //
        //====================================================================================================
        /// <summary>
        /// Returns true and the value if content is a TData, or is a number that can be held by the numeric type TData.
        /// Returns false (a cache miss) for any other type, for a fraction read as an integer type, and for a number out of range.
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="content"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        public static bool tryConvert<TData>(object content, out TData value) {
            if (content is TData typedContent) {
                value = typedContent;
                return true;
            }
            value = default;
            Type targetType = Nullable.GetUnderlyingType(typeof(TData)) ?? typeof(TData);
            if (content is null || !isNumeric(targetType) || !isNumeric(content.GetType())) { return false; }
            if (isInteger(targetType) && !isInteger(content.GetType())) { return false; }
            try {
                // -- an enum is stored as its number. Type.GetTypeCode() of an enum is the code of its underlying type
                Type numberType = targetType.IsEnum ? Enum.GetUnderlyingType(targetType) : targetType;
                object number = Convert.ChangeType(content, numberType, CultureInfo.InvariantCulture);
                value = (TData)(targetType.IsEnum ? Enum.ToObject(targetType, number) : number);
                return true;
            } catch (OverflowException) {
                return false;
            }
        }
        //
        private static bool isInteger(Type type) {
            TypeCode code = Type.GetTypeCode(type);
            return code >= TypeCode.SByte && code <= TypeCode.UInt64;
        }
        //
        private static bool isNumeric(Type type) {
            TypeCode code = Type.GetTypeCode(type);
            return code >= TypeCode.SByte && code <= TypeCode.Decimal;
        }
    }
}
