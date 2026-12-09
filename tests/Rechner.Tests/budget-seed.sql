-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1.
-- Rechner keeps no data of its own (the machines come from the data source), so there is nothing to seed; the statement only keeps the parameter in use.
select $1::uuid;
