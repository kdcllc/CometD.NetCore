namespace CometD.NetCore.PubSub.Tests.Avro
{
    internal static class TestSchemas
    {
        public const string PlatformEvent = @"{""type"":""record"",""name"":""Order__e"",""fields"":[
            {""name"":""Text__c"",""type"":""string""},
            {""name"":""CreatedDate"",""type"":""long""},
            {""name"":""Count__c"",""type"":""int""},
            {""name"":""Amount__c"",""type"":""double""},
            {""name"":""Ratio__c"",""type"":""float""},
            {""name"":""Active__c"",""type"":""boolean""},
            {""name"":""Note__c"",""type"":[""null"",""string""],""default"":null},
            {""name"":""Big__c"",""type"":[""null"",""long""],""default"":null},
            {""name"":""Address"",""type"":{""type"":""record"",""name"":""Address"",""fields"":[{""name"":""City"",""type"":""string""}]}},
            {""name"":""Tags"",""type"":{""type"":""array"",""items"":""string""}},
            {""name"":""Kind"",""type"":{""type"":""enum"",""name"":""Kind"",""symbols"":[""NEW"",""OLD""]}},
            {""name"":""Raw"",""type"":""bytes""},
            {""name"":""Props"",""type"":{""type"":""map"",""values"":""long""}},
            {""name"":""Mixed"",""type"":[""null"",""long"",""string""]},
            {""name"":""Hash"",""type"":{""type"":""fixed"",""name"":""Hash"",""size"":2}}
        ]}";

        // Positions: 0 header, 1 Name (compound), 2..11 F2..F11.
        public const string ChangeEvent = @"{""type"":""record"",""name"":""ContactChangeEvent"",""fields"":[
            {""name"":""ChangeEventHeader"",""type"":{""type"":""record"",""name"":""ChangeEventHeader"",""fields"":[
                {""name"":""entityName"",""type"":""string""},
                {""name"":""changedFields"",""type"":{""type"":""array"",""items"":""string""}},
                {""name"":""nulledFields"",""type"":{""type"":""array"",""items"":""string""}},
                {""name"":""diffFields"",""type"":{""type"":""array"",""items"":""string""}}]}},
            {""name"":""Name"",""type"":[""null"",{""type"":""record"",""name"":""PersonName"",""fields"":[
                {""name"":""Salutation"",""type"":[""null"",""string""]},
                {""name"":""FirstName"",""type"":[""null"",""string""]},
                {""name"":""LastName"",""type"":[""null"",""string""]}]}]},
            {""name"":""F2"",""type"":[""null"",""string""]},
            {""name"":""F3"",""type"":[""null"",""string""]},
            {""name"":""F4"",""type"":[""null"",""string""]},
            {""name"":""F5"",""type"":[""null"",""string""]},
            {""name"":""F6"",""type"":[""null"",""string""]},
            {""name"":""F7"",""type"":[""null"",""string""]},
            {""name"":""F8"",""type"":[""null"",""string""]},
            {""name"":""F9"",""type"":[""null"",""string""]},
            {""name"":""F10"",""type"":[""null"",""string""]},
            {""name"":""F11"",""type"":[""null"",""string""]}
        ]}";
    }
}
