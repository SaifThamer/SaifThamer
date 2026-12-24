#!/bin/sh
# Runs every test against a real PostgreSQL. See tests/InternalWorkflow.Tests/ServerFixture.cs for the two variables.
: "${IW_TEST_PG:?Set IW_TEST_PG to a superuser connection string}"
exec dotnet test tests/InternalWorkflow.Tests "$@"
