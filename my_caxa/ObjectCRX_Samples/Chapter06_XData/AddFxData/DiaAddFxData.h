#pragma once
#include "afxwin.h"
#include "Resource.h"


// CDiaAddFxData dialog

class CDiaAddFxData : public CDialogEx
{
	DECLARE_DYNAMIC(CDiaAddFxData)

public:
	CDiaAddFxData(CWnd* pParent = NULL);   // standard constructor
	virtual ~CDiaAddFxData();

// Dialog Data
	enum { IDD = IDD_DIALOG_ADDDATA };

protected:
	virtual void DoDataExchange(CDataExchange* pDX);    // DDX/DDV support

	DECLARE_MESSAGE_MAP()
public:
	CComboBox m_ctrCombpx;
	virtual BOOL OnInitDialog();
	CString m_strValue;
	CEdit m_nValue;
	double m_dValue;
	int m_nInt;
	double m_dX;
	double m_dY;
	double m_dZ;
	int m_nCount;
	int m_nType;
	afx_msg void OnBnClickedOk();
	afx_msg void OnCbnSelchangeComboType();
};
