#pragma once
#include "resource.h"
#include "cduiBaseDialog.h"

// CModelessDlg dialog

class CModelessDlg : public CAdUiBaseDialog
{
	DECLARE_DYNAMIC(CModelessDlg)

public:
	CModelessDlg(CWnd* pParent = NULL);   // standard constructor
	virtual ~CModelessDlg();

// Dialog Data
	enum { IDD = IDD_DIALOG_MODELESS };

protected:
	virtual void DoDataExchange(CDataExchange* pDX);    // DDX/DDV support
	DECLARE_MESSAGE_MAP()
public:
	virtual BOOL OnInitDialog();
	afx_msg void OnBnClickedButtonPickSt();
public:
	CString m_strStX;
	CEdit m_editStx;
	afx_msg void OnBnClickedCancel();
	virtual void PostNcDestroy();
};
