use super::*;

/// Which end of the link the viewed task is.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, uniffi::Enum)]
#[serde(rename_all = "lowercase")]
pub enum LinkDirection {
    /// The viewed task is the source: it blocks, relates to, or has the evidence.
    Out,
    /// The viewed task is the target: it is blocked by, or related from, the other item.
    In,
}

/// A link seen from one task. `task_id`, `project_id`, `display_id`, and `title` name the other item and are empty
/// for evidence, whose `target_ref` is the URL or path.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize, uniffi::Record)]
pub struct LinkView {
    pub id: String,
    pub kind: LinkKind,
    pub direction: LinkDirection,
    pub task_id: String,
    pub project_id: String,
    pub display_id: String,
    pub title: String,
    pub done: bool,
    pub archived: bool,
    pub target_ref: String,
}

const MAX_REFERENCE_LEN: usize = 2048;

/// An evidence reference as stored: trimmed, not empty, at most 2048 characters, no control characters.
pub(crate) fn normalized_reference(value: &str) -> Result<String, CoreError> {
    let reference = value.trim();
    if reference.is_empty() {
        return Err(CoreError::invalid("An evidence reference cannot be empty."));
    }
    if reference.chars().count() > MAX_REFERENCE_LEN {
        return Err(CoreError::invalid(format!("An evidence reference is at most {MAX_REFERENCE_LEN} characters.")));
    }
    if reference.chars().any(char::is_control) {
        return Err(CoreError::invalid("An evidence reference cannot contain control characters."));
    }
    Ok(reference.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn validates_references() {
        assert_eq!(normalized_reference("  https://example.com/a  ").unwrap(), "https://example.com/a");
        for bad in ["", "   ", "a\nb", "a\u{7}b"] {
            assert!(normalized_reference(bad).is_err(), "{bad:?}");
        }
        assert!(normalized_reference(&"x".repeat(2049)).is_err());
        assert!(normalized_reference(&"x".repeat(2048)).is_ok());
    }
}
