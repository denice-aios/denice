/// A version. Checks: lines on a type are not a test's.
pub struct Version;

#[cfg(test)]
#[path = "version_tests.rs"]
mod tests;
