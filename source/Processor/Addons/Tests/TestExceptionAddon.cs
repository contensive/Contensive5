using System;
using Contensive.BaseClasses;
//
namespace Contensive.Processor.Addons {
    //
    public class TestExceptionAddon : AddonBaseClass {
        //
        //====================================================================================================
        /// <summary>
        /// Code created in the namespace.class that can be attached to an addon record for tests.
        /// Always throws, to test how core handles an exception in addon code (for example the page cache error counter).
        /// </summary>
        /// <param name="cp"></param>
        /// <returns></returns>
        public override object Execute(CPBaseClass cp) {
            throw new InvalidOperationException("TestExceptionAddon always throws");
        }
    }
}
