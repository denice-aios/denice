// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `report` (kept in their own file so coverage counts only product code, as on the .NET side).

use super::*;

#[test]
fn each_step_fails_with_its_own_exit_code() {
    let steps = [Step::OwnPath, Step::Place, Step::LoadLibrary, Step::Function, Step::CommandLine];
    let codes: Vec<i32> = steps.iter().map(|step| failure(*step, "reason")).collect();
    assert_eq!(codes, [100, 101, 102, 103, 104]);
}
