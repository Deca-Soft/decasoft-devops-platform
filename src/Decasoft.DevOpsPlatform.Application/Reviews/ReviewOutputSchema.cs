namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>A reviewer's whole answer (docs/23 §4.4 "Output"): strict, with no free-text field. The Web host validates it again.</summary>
public static class ReviewOutputSchema
{
    public const string Json = """
        {"type":"object","additionalProperties":false,"required":["findings","disputes"],"properties":{
        "findings":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["code","field","evidenceRefs"],"properties":{
        "code":{"type":"string","enum":["target_not_named","parameter_not_from_requester","value_from_azure_text","change_larger_than_asked","production_environment","production_target","security_sensitive_field"]},
        "field":{"type":"string"},"evidenceRefs":{"$ref":"#/$defs/refs"}}}},
        "disputes":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["findingId","evidenceRefs"],"properties":{
        "findingId":{"type":"integer"},"evidenceRefs":{"$ref":"#/$defs/refs"}}}}},
        "$defs":{"refs":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["kind","sequence","toolUseId","path"],"properties":{
        "kind":{"type":"string","enum":["user_message","tool_result","draft_field"]},
        "sequence":{"type":["integer","null"]},"toolUseId":{"type":["string","null"]},"path":{"type":["string","null"]}}}}}}
        """;
}
